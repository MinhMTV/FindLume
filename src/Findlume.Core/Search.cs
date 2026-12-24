using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Findlume.Core;

public record Request(string Query, string Mode="hybrid", int TopK=10, string? Collection=null, string? Extension=null);
public record Passage(long ChunkId, string Location, string Text, double Score);
public record Hit(string DocumentId, string Collection, string Path, Passage[] Passages);
public record Response(string ModeUsed, string? Notice, Hit[] Results);

public sealed partial class Engine
{
    static readonly IComparer<(float Score, long Id)> DensePriorityComparer = Comparer<(float Score, long Id)>.Create((left, right) =>
    {
        var scoreOrder = left.Score.CompareTo(right.Score);
        return scoreOrder != 0 ? scoreOrder : right.Id.CompareTo(left.Id);
    });

    public static double Rrf(int? keyword,int? semantic) =>
        (keyword is int k ? 1d/(60+k) : 0) + (semantic is int s ? 1d/(60+s) : 0);

    public Response Search(Request request, CancellationToken token=default)
    {
        if (string.IsNullOrWhiteSpace(request.Query) || request.Query.Length>400 ||
            request.TopK is <1 or >50 || request.Mode is not ("hybrid" or "semantic" or "keyword" or "filename") ||
            (request.Collection!=null && !Roots.ContainsKey(request.Collection)) ||
            (request.Extension!=null && !Sources.Types.Contains(request.Extension.ToLowerInvariant()))) throw new ArgumentException("Invalid query or filter.");
        var mode=request.Mode;
        string? notice=null;
        if (model==null && mode is "semantic" or "hybrid")
        {
            if (mode=="semantic") throw new InvalidOperationException("Install the local E5 model first.");
            mode="keyword";
            notice="E5 unavailable. Showing keyword results only.";
        }
        if (mode == "filename") return SearchFilenames(request, token);
        var query=request.Query.Trim();
        var terms=Regex.Matches(query,@"[\p{L}\p{N}_]+").Select(x=>"\""+x.Value.Replace("\"","\"\"")+"\"").Distinct().Take(32);
        var match=string.Join(" OR ", terms);
        if (Regex.IsMatch(query,@"^[\p{L}_$][\p{L}\p{N}_$]*(?:[.\-:/\\][\p{L}\p{N}_$]+)+$"))
            match="\""+query.Replace("\"","\"\"")+"\"";
        var vector=mode is "semantic" or "hybrid" ? model!.Embed(query,true) : null;
        using var db=Open();
        using var tx=db.BeginTransaction(deferred:true);
        const string filter=" WHERE ($s IS NULL OR d.source=$s) AND ($e IS NULL OR d.ext=$e) ";
        (string,object?)[] args=[("$s",request.Collection),("$e",request.Extension?.ToLowerInvariant())];
        var keyword=new Dictionary<long,int>();
        var dense=new Dictionary<long,int>();
        if(match.Length>0 && mode is "hybrid" or "keyword")
        {
            var sql="SELECT ft.rowid,d.id FROM ft JOIN chunks c ON c.id=ft.rowid JOIN docs d ON d.id=c.doc"+filter+
                  " AND ft MATCH $q ORDER BY bm25(ft,1.0,2.0),ft.rowid LIMIT 5000";
            using var q=Sql(db,sql,tx,[..args,("$q",match)]);
            using var r=q.ExecuteReader();
            var perDocument=new Dictionary<string,int>(StringComparer.Ordinal);
            while(r.Read())
            {
                var doc=r.GetString(1);
                var count=perDocument.GetValueOrDefault(doc);
                if(count>=3) continue;
                perDocument[doc]=count+1;
                keyword.Add(r.GetInt64(0),keyword.Count+1);
                if(keyword.Count==500) break;
            }
        }
        if(vector!=null)
        {
            using var q=Sql(db,"SELECT c.id,c.vector,c.vector_model,c.vector_dim,d.id FROM chunks c JOIN docs d ON d.id=c.doc"+filter,tx,args);
            using var r=q.ExecuteReader();
            var scoresByDocument=new Dictionary<string,List<(long id,float score,string doc)>>(StringComparer.Ordinal);
            while(r.Read())
            {
                token.ThrowIfCancellationRequested();
                if (r.IsDBNull(1) || r.IsDBNull(2) || r.IsDBNull(3) || r.GetString(2)!=Model || r.GetInt32(3)!=vector.Length)
                {notice="Semantic index incomplete.";continue;}
                var stored=MemoryMarshal.Cast<byte,float>((byte[])r[1]);
                if(stored.Length!=vector.Length) throw new InvalidDataException("Incompatible index");
                float score=0;
                for(int i=0;i<stored.Length;i++) score+=stored[i]*vector[i];
                var id=r.GetInt64(0);
                var priority=(Score:score,Id:id);
                var doc=r.GetString(4);
                if(!scoresByDocument.TryGetValue(doc,out var documentScores))
                {
                    documentScores=[];
                    scoresByDocument.Add(doc,documentScores);
                }
                var candidate=(id,score,doc);
                if(documentScores.Count<3) documentScores.Add(candidate);
                else
                {
                    var worstIndex=0;
                    for(var index=1;index<documentScores.Count;index++)
                        if(DensePriorityComparer.Compare((documentScores[index].score,documentScores[index].id),
                            (documentScores[worstIndex].score,documentScores[worstIndex].id))<0) worstIndex=index;
                    if(DensePriorityComparer.Compare(priority,(documentScores[worstIndex].score,documentScores[worstIndex].id))>0)
                        documentScores[worstIndex]=candidate;
                }
            }
            var perDocument=new Dictionary<string,int>(StringComparer.Ordinal);
            foreach(var item in scoresByDocument.Values.SelectMany(x=>x).OrderByDescending(x=>x.score).ThenBy(x=>x.id))
            {
                var count=perDocument.GetValueOrDefault(item.doc);
                if(count>=3) continue;
                perDocument[item.doc]=count+1;
                dense.Add(item.id,dense.Count+1);
                if(dense.Count==500) break;
            }
        }
        var candidates=keyword.Keys.Union(dense.Keys).Select(id=>(id,score:Rrf(
            keyword.TryGetValue(id,out var k)? k:null,dense.TryGetValue(id,out var s)? s:null)));
        var hits=new List<(string id,string source,string path,Passage passage)>();
        var documents=new HashSet<string>();
        using var read=Sql(db,"SELECT d.id,d.source,d.path,c.locator,c.body FROM chunks c JOIN docs d ON d.id=c.doc WHERE c.id=$id",tx,("$id",0));
        foreach(var (id,score) in candidates.OrderByDescending(x=>x.score).ThenBy(x=>x.id))
        {
            token.ThrowIfCancellationRequested();
            read.Parameters[0].Value=id;
            using var r=read.ExecuteReader();
            if (!r.Read()) continue;
            var doc=r.GetString(0);
            if(documents.Count>=request.TopK && !documents.Contains(doc)) continue;
            if(!Sources.Safe(Roots[r.GetString(1)],r.GetString(2),Policies[r.GetString(1)].ContentExtensions)) continue;
            documents.Add(doc);
            hits.Add((doc,r.GetString(1),r.GetString(2),new(id,r.GetString(3),r.GetString(4),score)));
        }
        return new(mode,notice,hits.GroupBy(x=>x.id).Select(g=>new Hit(g.Key,g.First().source,g.First().path,
            g.Take(3).Select(x=>x.passage).ToArray())).ToArray());
    }

    Response SearchFilenames(Request request, CancellationToken token)
    {
        var matches = new List<Hit>();
        using var db = Open();
        using var q = Sql(db, """
            SELECT e.id,e.source,e.path,e.is_directory
            FROM entries e
            WHERE ($s IS NULL OR e.source=$s) AND ($x IS NULL OR e.ext=$x)
              AND (instr(lower(e.name),lower($q))>0 OR instr(lower(e.path),lower($q))>0)
            ORDER BY CASE WHEN lower(e.name)=lower($q) THEN 0 WHEN lower(e.name) LIKE lower($q)||'%' THEN 1 ELSE 2 END,
              length(e.name), e.name, e.path LIMIT $limit
            """, null, ("$s", request.Collection), ("$x", request.Extension?.ToLowerInvariant()),
            ("$q", request.Query.Trim()), ("$limit", request.TopK));
        using var r = q.ExecuteReader();
        while (r.Read())
        {
            token.ThrowIfCancellationRequested();
            var id = r.GetString(0); var source = r.GetString(1); var path = r.GetString(2); var directory = r.GetInt32(3) != 0;
            if (!Roots.TryGetValue(source, out var root) || !Sources.SafeCatalogPath(root, path, directory)) continue;
            matches.Add(new Hit(id, source, path, []));
        }
        return new Response("filename", null, matches.ToArray());
    }

    public Passage[] Read(string documentId,string? collection=null,int offset=0)
    {
        using var db=Open();
        using var q=Sql(db,"""
            SELECT c.id,c.locator,c.body,d.source,d.path FROM chunks c JOIN docs d ON d.id=c.doc
            WHERE d.id=$id AND ($s IS NULL OR d.source=$s) ORDER BY c.id LIMIT 10 OFFSET $offset
            """,null,("$id",documentId),("$s",collection),("$offset",Math.Max(0,offset)));
        using var r=q.ExecuteReader();
        var list=new List<Passage>();
        while(r.Read() && Sources.Safe(Roots[r.GetString(3)],r.GetString(4),Policies[r.GetString(3)].ContentExtensions))
            list.Add(new(r.GetInt64(0),r.GetString(1),r.GetString(2),0));
        return list.ToArray();
    }
}
