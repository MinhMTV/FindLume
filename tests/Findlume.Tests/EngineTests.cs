using Findlume.Core;
using Microsoft.Data.Sqlite;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

public class EngineTests : IDisposable
{
    readonly string dir=Directory.CreateTempSubdirectory().FullName;
    string Root=>Path.Combine(dir,"a");
    string Db=>Path.Combine(dir,"index.db");
    readonly Collection[] roots;
    public EngineTests() {
        roots=[new("a",Root),new("b",Path.Combine(dir,"b"))];
        foreach(var c in roots)Directory.CreateDirectory(c.Root);
        File.WriteAllText(Path.Combine(Root,"notes.md"),"# Work\nFlexible remote work is available for employees.");
        File.WriteAllText(Path.Combine(roots[1].Root,"Food.txt"),"Seasonal tomatoes and pizza.");
    }
    public void Dispose(){SqliteConnection.ClearAllPools();Directory.Delete(dir,true);}
    [Fact]
    public async Task Incremental()
    {
        var e=new Engine(Db,roots);
        Assert.Equal(1,(await e.Reconcile("a")).Updated);
        Assert.Equal(0,(await e.Reconcile("a")).Updated);
        var hit=Assert.Single(new Engine(Db,roots).Search(new("remote")).Results);
        Assert.Contains("L1",hit.Passages.First().Location);
        var f=Path.Combine(Root,"notes.md");
        File.WriteAllText(f,"new identifier QUARTZ");
        await e.Reconcile("a");
        Assert.Empty(e.Search(new("remote")).Results);
        Assert.Single(e.Search(new("QUARTZ")).Results);
        File.Move(f,f+".txt");
        Assert.Equal(1,(await e.Reconcile("a")).Removed);
        Assert.Empty(e.Read(hit.DocumentId));
        File.Delete(f+".txt");
        Assert.Equal(1,(await e.Reconcile("a")).Removed);
        Assert.Empty(e.Search(new("QUARTZ")).Results);
    }
    [Fact]
    public async Task FilenameCatalogIncludesDirectoriesUnknownAndEmptyFilesWithoutPassages()
    {
        Directory.CreateDirectory(Path.Combine(Root, "Archive Folder"));
        File.WriteAllBytes(Path.Combine(Root, "Archive-2026.zip"), [0x50, 0x4b, 0x03, 0x04]);
        File.WriteAllText(Path.Combine(Root, "empty.txt"), "");
        var engine = new Engine(Db, roots);
        await engine.Reconcile("a");
        var archive = Assert.Single(engine.Search(new("Archive-2026.zip", "filename", Collection: "a")).Results);
        Assert.Equal("Archive-2026.zip", archive.Path);
        Assert.Empty(archive.Passages);
        Assert.Equal("Archive Folder", Assert.Single(engine.Search(new("Archive Folder", "filename", Collection: "a")).Results).Path);
        Assert.Equal("empty.txt", Assert.Single(engine.Search(new("empty.txt", "filename", Collection: "a")).Results).Path);
        Assert.Empty(engine.Search(new("Archive-2026.zip", "keyword", Collection: "a")).Results);
    }

    [Fact]
    public async Task ContentPolicyFiltersTextButLeavesFilenameMetadataSearchable()
    {
        File.WriteAllText(Path.Combine(Root, "library.cs"), "private marker from C sharp file");
        var policy = IndexPolicy.Default with { ContentExtensions = [".md"] };
        var engine = new Engine(Db, [new Collection("a", Root, policy)]);
        await engine.Reconcile("a");
        Assert.Single(engine.Search(new("remote", "keyword", Collection: "a")).Results);
        Assert.Empty(engine.Search(new("private marker", "keyword", Collection: "a")).Results);
        Assert.Equal("library.cs", Assert.Single(engine.Search(new("library.cs", "filename", Collection: "a")).Results).Path);
    }

    [Fact]
    public async Task OfficeWordAndWorkbookTextIsIndexedWithSourceLocators()
    {
        var wordPath = Path.Combine(Root, "minutes.docx");
        using (var stream = new MemoryStream())
        {
            using (var word = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true))
            {
                var part = word.AddMainDocumentPart();
                part.Document = new Document(new Body(new Paragraph(new Run(new Text("OpenXML Word reference marker")))));
                part.Document.Save();
            }
            await File.WriteAllBytesAsync(wordPath, stream.ToArray());
        }

        var workbookPath = Path.Combine(Root, "budget.xlsx");
        using (var stream = new MemoryStream())
        {
            using (var workbook = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook, true))
            {
                var workbookPart = workbook.AddWorkbookPart();
                workbookPart.Workbook = new DocumentFormat.OpenXml.Spreadsheet.Workbook();
                var sheetPart = workbookPart.AddNewPart<WorksheetPart>();
                sheetPart.Worksheet = new DocumentFormat.OpenXml.Spreadsheet.Worksheet(
                    new DocumentFormat.OpenXml.Spreadsheet.SheetData(
                        new DocumentFormat.OpenXml.Spreadsheet.Row(new DocumentFormat.OpenXml.Spreadsheet.Cell
                        {
                            CellReference = "A1",
                            DataType = DocumentFormat.OpenXml.Spreadsheet.CellValues.InlineString,
                            InlineString = new DocumentFormat.OpenXml.Spreadsheet.InlineString(new Text("OpenXML spreadsheet marker"))
                        })));
                workbookPart.Workbook.AppendChild(new DocumentFormat.OpenXml.Spreadsheet.Sheets(
                    new DocumentFormat.OpenXml.Spreadsheet.Sheet
                    {
                        Id = workbookPart.GetIdOfPart(sheetPart), SheetId = 1, Name = "Forecast"
                    }));
                workbookPart.Workbook.Save();
            }
            await File.WriteAllBytesAsync(workbookPath, stream.ToArray());
        }

        var engine = new Engine(Db, roots);
        var result = await engine.Reconcile("a");
        Assert.Equal(0, result.Failed);
        Assert.Equal(3, result.Updated);
        var wordHit = Assert.Single(engine.Search(new("Word reference", "keyword", Collection: "a")).Results);
        Assert.Equal("minutes.docx", wordHit.Path);
        Assert.StartsWith("P", Assert.Single(wordHit.Passages).Location);
        var sheetHit = Assert.Single(engine.Search(new("spreadsheet", "keyword", Collection: "a")).Results);
        Assert.Equal("budget.xlsx", sheetHit.Path);
        Assert.StartsWith("Forecast R", Assert.Single(sheetHit.Passages).Location);
    }

    [Theory]
    [InlineData("The review is on 14 June [1].", 1, true)]
    [InlineData("The review is on 14 June [2].", 1, false)]
    [InlineData("No citation was produced.", 1, false)]
    [InlineData("No evidence.", 0, false)]
    public void RagAnswersRequireOnlyCitationsFromRetrievedSources(string answer, int sourceCount, bool expected) =>
        Assert.Equal(expected, RagContext.HasValidCitations(answer, sourceCount));

    [Fact]
    public void RagUsesVerifiedRetrievedExcerptsWhenModelCitationsAreInvalid()
    {
        var evidence = new RagEvidence("", [
            new(1, "doc-a", "a", "Handbook.md", "L1–2", "Flexible remote work is available for employees on Fridays."),
            new(2, "doc-b", "a", "Notes.md", "L3", "A second relevant excerpt.")
        ]);
        var reply = RagContext.UseRetrievedExcerpts(evidence);
        Assert.True(reply.ExtractiveFallback);
        Assert.Equal(2, reply.Sources.Length);
        Assert.Contains("[1] Flexible remote work is available for employees on Fridays.", reply.Answer);
        Assert.True(RagContext.HasValidCitations(reply.Answer, reply.Sources.Length));
    }

    [Fact]
    public void RagModelRecommendationUsesAvailableVramAndSystemMemory()
    {
        const ulong gib = 1024UL * 1024 * 1024;

        Assert.Equal(RagModels.Balanced, RagModels.Recommend(32 * gib, 7 * gib));
        Assert.Equal(RagModels.Compact, RagModels.Recommend(32 * gib, 6 * gib));
        Assert.Equal(RagModels.Compact, RagModels.Recommend(8 * gib, 8 * gib));
    }

    [Fact]
    public void RagContextHasBoundedNumberedEvidenceAndPreservesSourceLocators()
    {
        var response = new Response("hybrid", null,
        [
            new Hit("doc-a", "a", "minutes.docx", [new(1, "P4", new string('w', 1_000), 0.1), new(2, "P8", "second passage", 0.09)]),
            new Hit("doc-b", "b", "forecast.xlsx", [new(3, "Forecast R3", "quarterly total", 0.08)])
        ]);
        var evidence = RagContext.Build(response, maxCharacters: 1_100, maxPerDocument: 1);
        Assert.Equal(2, evidence.Sources.Length);
        Assert.Contains("[1] minutes.docx (P4)", evidence.Context);
        Assert.Contains("[2] forecast.xlsx (Forecast R3)", evidence.Context);
        Assert.Equal(1_000, evidence.Sources[0].Text.Length);
        Assert.Throws<ArgumentOutOfRangeException>(() => RagContext.Build(response, maxCharacters: 100));
    }

    [Fact]
    public async Task PersistedFileChangeUpdatesOnlyThatFileAndResumesFromDatabase()
    {
        var engine = new Engine(Db, roots);
        await engine.Reconcile("a");
        var path = Path.Combine(Root, "notes.md");
        await File.WriteAllTextAsync(path, "targeted watcher marker");
        engine.QueueFileChange("a", "notes.md");
        await Task.Delay(550);
        var restarted = new Engine(Db, roots);
        var pending = Assert.Single(restarted.GetPendingFileChanges());
        Assert.Equal("notes.md", pending.RelativePath);
        Assert.Equal(1, (await restarted.ReconcileFile(pending.Collection, pending.RelativePath)).Updated);
        Assert.Single(restarted.Search(new("targeted watcher marker", "keyword", Collection: "a")).Results);
        Assert.Empty(restarted.Search(new("remote", "keyword", Collection: "a")).Results);
        restarted.CompleteFileChange(pending.Collection, pending.RelativePath);
        Assert.Empty(restarted.GetPendingFileChanges());
    }

    [Fact]
    public async Task FileSizeLimitSkipsContentButKeepsMetadata()
    {
        var large = Path.Combine(Root, "large.txt");
        await File.WriteAllTextAsync(large, new string('a', 1_100_000));
        var policy = IndexPolicy.Default with { MaxFileBytes = 1024 * 1024 };
        var engine = new Engine(Db, [new Collection("a", Root, policy)]);
        var scan = await engine.Reconcile("a");
        Assert.Equal(1, scan.Skipped);
        Assert.True(scan.Complete);
        Assert.Empty(engine.Search(new("aaaaaa", "keyword", Collection: "a")).Results);
        Assert.Equal("large.txt", Assert.Single(engine.Search(new("large.txt", "filename", Collection: "a")).Results).Path);
    }

    [Fact]
    public async Task CappedScanKeepsPreviouslyIndexedRowsOutsideTheCurrentBudget()
    {
        for (var i = 0; i < 101; i++)
            await File.WriteAllTextAsync(Path.Combine(Root, $"budget-{i:D3}.md"), $"budget sentinel {i:D3}");
        var fullPolicy = IndexPolicy.Default with { MaxContentFiles = 200 };
        var full = new Engine(Db, [new Collection("a", Root, fullPolicy)]);
        Assert.True((await full.Reconcile("a")).Complete);
        Assert.Contains(full.Search(new("budget sentinel 100", "keyword", TopK: 50, Collection: "a")).Results, hit => hit.Path == "budget-100.md");

        var limitedPolicy = fullPolicy with { MaxContentFiles = 100 };
        var limited = new Engine(Db, [new Collection("a", Root, limitedPolicy)]);
        var scan = await limited.Reconcile("a");
        Assert.False(scan.Complete);
        Assert.Contains(limited.Search(new("budget sentinel 100", "keyword", TopK: 50, Collection: "a")).Results, hit => hit.Path == "budget-100.md");
    }
    [Fact]
    public async Task Scoped()
    {
        var e=new Engine(Db,roots);
        await e.Reconcile("a");await e.Reconcile("b");
        Assert.Empty(e.Search(new("pizza",Collection:"a")).Results);
        Assert.Empty(e.Search(new("pizza",Extension:".md")).Results);
        Assert.Single(e.Search(new("food","filename")).Results);
        Assert.Equal("keyword",e.Search(new("pizza")).ModeUsed);
        Assert.Throws<InvalidOperationException>(()=>e.Search(new("remote","semantic")));
        Assert.Throws<ArgumentException>(()=>e.Search(new("x",TopK:100)));
        Assert.Empty(e.Search(new("\"* : ( )")).Results);
        var onlyA=new Engine(Db,[roots[0]]);
        Assert.Empty(onlyA.Search(new("pizza")).Results);
    }
    [Fact]
    public async Task Restricted()
    {
        File.WriteAllText(Path.Combine(Root,".env.txt"),"hidden");
        Directory.CreateDirectory(Path.Combine(Root,"private"));
        File.WriteAllText(Path.Combine(Root,"private","nested.md"),"private nested phrase");
        Assert.False(Sources.Safe(Root,"../b/Food.txt"));
        if(!OperatingSystem.IsWindows()) File.CreateSymbolicLink(Path.Combine(Root,"link.txt"),Path.Combine(dir,"b","Food.txt"));
        var e=new Engine(Db,roots);
        Assert.Equal(1,(await e.Reconcile("a")).Checked);
        Assert.Empty(e.Search(new("hidden")).Results);
        Assert.Empty(e.Search(new("nested")).Results);
    }
    sealed class Fake : IEmbeddingProvider
    {
        public string Revision=>"fixture";
        public float[] Embed(string t,bool query)=>t.Contains("pizza") || t.Contains("Essen") ? [1,0] : [0,1];
    }
    [Fact]
    public async Task Hybrid()
    {
        var e=new Engine(Db,roots,new Fake());
        await e.Reconcile("a"); await e.Reconcile("b");
        Assert.Equal("Food.txt",e.Search(new("Essen","semantic")).Results[0].Path);
        Assert.Equal("Food.txt",e.Search(new("pizza")).Results[0].Path);
        Assert.True(Engine.Rrf(2,2)>Engine.Rrf(1,null));
    }

    [Fact]
    public async Task ExactIdentifierAndCrossCollectionReadAreScoped()
    {
        File.WriteAllText(Path.Combine(Root,"Settings.cs"),"// Connection setting\nconst string key = \"FL-82:QZ-104\";");
        File.Copy(Path.Combine(AppContext.BaseDirectory,"..","..","..","..","..","samples","demo","Invoice.pdf"),
            Path.Combine(Root,"Invoice.pdf"));
        var e=new Engine(Db,roots);
        foreach(var c in roots) await e.Reconcile(c.Id);
        var pdf=Assert.Single(e.Search(new("QZ-104","keyword",1,Extension:".PDF")).Results);
        Assert.Equal("Invoice.pdf",pdf.Path);
        Assert.Equal("p. 2",Assert.Single(pdf.Passages).Location);
        var foreign=Assert.Single(e.Search(new("pizza","keyword",Collection:"b")).Results);
        Assert.Empty(e.Read(foreign.DocumentId,"a"));
        Assert.NotEmpty(e.Read(foreign.DocumentId,"b"));
    }

    [Fact]
    public async Task SchemaMigrationRejectsDowngradeAndPreservesLegacyRows()
    {
        using(var db=new SqliteConnection($"Data Source={Db}"))
        {
            db.Open();
            using var q=db.CreateCommand();
            q.CommandText="""
                PRAGMA journal_mode=WAL;
                CREATE TABLE docs(id TEXT PRIMARY KEY, source TEXT NOT NULL, path TEXT NOT NULL, ext TEXT, signature TEXT, revision TEXT, UNIQUE(source,path));
                CREATE TABLE chunks(id INTEGER PRIMARY KEY, doc TEXT REFERENCES docs(id) ON DELETE CASCADE, body TEXT NOT NULL, locator TEXT NOT NULL, vector BLOB);
                CREATE INDEX doc_idx ON chunks(doc);
                CREATE VIRTUAL TABLE ft USING fts5(body,path);
                CREATE TRIGGER remove_ft AFTER DELETE ON chunks BEGIN DELETE FROM ft WHERE rowid=old.id; END;
                CREATE TABLE roots(id TEXT PRIMARY KEY, location TEXT);
                INSERT INTO docs VALUES('legacy','a','notes.md','.md','hash','fixture');
                INSERT INTO chunks VALUES(1,'legacy','legacy migration phrase','L1',NULL);
                INSERT INTO ft(rowid,body,path) VALUES(1,'legacy migration phrase','notes.md');
                INSERT INTO roots VALUES('a',$root);
                PRAGMA user_version=1;
                """;
            q.Parameters.AddWithValue("$root",Root);
            q.ExecuteNonQuery();
        }
        var migrated=new Engine(Db,roots);
        Assert.Equal(8,await ReadVersion(Db));
        Assert.Single(migrated.Search(new("migration phrase","keyword")).Results);
        migrated.SaveJob(new(Guid.NewGuid(),"a","partial",1,new(1,1,0,0,2,false),"ScanLimitOrTraversalIncomplete",DateTimeOffset.UtcNow));
        var job = Assert.Single(migrated.GetJobs());
        Assert.Equal("partial",job.State);
        Assert.Equal(2,job.Result?.Skipped);
        Assert.False(job.Result?.Complete);

        var newer=Path.Combine(dir,"newer.db");
        using(var future=new SqliteConnection($"Data Source={newer}"))
        {
            future.Open(); using var q=future.CreateCommand(); q.CommandText="PRAGMA user_version=99"; q.ExecuteNonQuery();
        }
        Assert.Throws<InvalidDataException>(()=>new Engine(newer,roots));

        var rollback=Path.Combine(dir,"rollback.db");
        using(var old=new SqliteConnection($"Data Source={rollback}"))
        {
            old.Open(); using var q=old.CreateCommand();
            q.CommandText="""
                CREATE TABLE docs(id TEXT PRIMARY KEY, source TEXT NOT NULL, path TEXT NOT NULL, ext TEXT, signature TEXT, revision TEXT, UNIQUE(source,path));
                CREATE TABLE chunks(id INTEGER PRIMARY KEY, doc TEXT NOT NULL REFERENCES docs(id) ON DELETE CASCADE, body TEXT NOT NULL, locator TEXT NOT NULL, vector BLOB);
                CREATE INDEX doc_idx ON chunks(doc);
                CREATE VIRTUAL TABLE ft USING fts5(body,path);
                CREATE TRIGGER remove_ft AFTER DELETE ON chunks BEGIN DELETE FROM ft WHERE rowid=old.id; END;
                CREATE TABLE roots(id TEXT PRIMARY KEY, location TEXT);
                CREATE TABLE index_jobs(id TEXT);
                PRAGMA user_version=1;
                """;
            q.ExecuteNonQuery();
        }
        Assert.Throws<SqliteException>(()=>new Engine(rollback,roots));
        Assert.Equal(1,await ReadVersion(rollback));
    }

    [Fact]
    public async Task ReconcileReportsCurrentAndTotalContentFiles()
    {
        var engine = new Engine(Db, roots);
        var progress = new List<(int Current, int Total)>();
        var result = await engine.Reconcile("a", progress: (current, total) => progress.Add((current, total)));
        Assert.Equal(result.Checked, progress.Count);
        Assert.NotEmpty(progress);
        Assert.All(progress, item => Assert.Equal(result.Checked, item.Total));
        Assert.Equal(Enumerable.Range(1, result.Checked), progress.Select(item => item.Current));
    }

    [Fact]
    public async Task ReconfigureCollectionsImmediatelyAddsAndRemovesSources()
    {
        var engine = new Engine(Db, roots);
        await engine.Reconcile("a");
        var secondRoot = Path.Combine(dir, "second-source");
        Directory.CreateDirectory(secondRoot);
        await File.WriteAllTextAsync(Path.Combine(secondRoot, "second.md"), "fresh runtime source marker");
        await File.WriteAllTextAsync(Path.Combine(secondRoot, "excluded.txt"), "excluded until policy changes");

        var markdownOnly = IndexPolicy.Default with { ContentExtensions = [".md"] };
        await engine.ReconfigureCollectionsAsync([new Collection("b", secondRoot, markdownOnly)]);
        Assert.False(engine.Roots.ContainsKey("a"));
        Assert.Equal(Path.GetFullPath(secondRoot), engine.Roots["b"]);
        Assert.Equal([".md"], engine.Policies["b"].ContentExtensions);
        Assert.Empty(engine.Search(new("remote", "keyword")).Results);
        Assert.Equal(1, (await engine.Reconcile("b")).Updated);
        Assert.Single(engine.Search(new("fresh runtime source", "keyword", Collection: "b")).Results);
        Assert.Empty(engine.Search(new("excluded until policy changes", "keyword", Collection: "b")).Results);

        await engine.ReconfigureCollectionsAsync([new Collection("b", secondRoot, IndexPolicy.Default)]);
        Assert.Equal(1, (await engine.Reconcile("b")).Updated);
        Assert.Single(engine.Search(new("excluded until policy changes", "keyword", Collection: "b")).Results);
    }

    static async Task<int> ReadVersion(string path)
    {
        using var db=new SqliteConnection($"Data Source={path}");
        await db.OpenAsync(); using var q=db.CreateCommand(); q.CommandText="PRAGMA user_version";
        return Convert.ToInt32(await q.ExecuteScalarAsync());
    }

    [Fact]
    public async Task FailedReplacementKeepsTheLastGoodDocument()
    {
        var e=new Engine(Db,roots,content:new FailingExtractor());
        Assert.Equal(1,(await e.Reconcile("a")).Updated);
        File.WriteAllText(Path.Combine(Root,"notes.md"),"new content that cannot be parsed");
        var scan=await e.Reconcile("a");
        Assert.Equal(1,scan.Failed);
        Assert.Single(e.Search(new("remote","keyword")).Results);
        Assert.Empty(e.Search(new("cannot","keyword")).Results);
    }

    [Fact]
    public async Task UnavailableRootDoesNotDeleteTheStoredIndex()
    {
        var e=new Engine(Db,roots);
        await e.Reconcile("a");
        var detached=Path.Combine(dir,"detached-root");
        Directory.Move(Root,detached);
        await Assert.ThrowsAnyAsync<IOException>(()=>e.Reconcile("a"));
        Directory.Move(detached,Root);
        Assert.Single(e.Search(new("remote","keyword")).Results);
    }

    [Fact]
    public async Task OneLargeDocumentCannotFillTheKeywordCandidateList()
    {
        File.WriteAllText(Path.Combine(Root,"large.md"),"large fixture");
        File.WriteAllText(Path.Combine(Root,"target.md"),"needle target passage");
        var e=new Engine(Db,roots,content:new ManySections());
        await e.Reconcile("a");
        var hits=e.Search(new("needle","keyword",2,Collection:"a")).Results;
        Assert.Equal(2,hits.Length);
        Assert.Contains(hits,hit=>hit.Path=="target.md");
        Assert.True(hits.Single(hit=>hit.Path=="large.md").Passages.Length<=3);
    }

    sealed class ManySections : IContentExtractor
    {
        readonly Extractor inner=new();
        public IEnumerable<Section> Read(string extension,byte[] bytes,CancellationToken token)
        {
            if(System.Text.Encoding.UTF8.GetString(bytes)=="large fixture")
                return Enumerable.Range(0,600).Select(i=>new Section($"needle repeated passage {i}",$"L{i+1}"));
            return inner.Read(extension,bytes,token);
        }
    }

    sealed class FailingExtractor : IContentExtractor
    {
        readonly Extractor inner=new();
        public IEnumerable<Section> Read(string extension,byte[] bytes,CancellationToken token)
        {
            if(System.Text.Encoding.UTF8.GetString(bytes).Contains("cannot be parsed")) throw new InvalidDataException();
            return inner.Read(extension,bytes,token);
        }
    }
    [Fact]
    public async Task RealModelWhenConfigured()
    {
        var path=Environment.GetEnvironmentVariable("FINDLUME_TEST_MODEL");
        if(string.IsNullOrEmpty(path))return;
        using var e5=new E5(path);
        var chunks=e5.Split(new string('本',900),480).ToArray();
        Assert.True(chunks.Length>1);
        Assert.All(chunks,chunk=>Assert.Equal(384,e5.Embed(chunk,false).Length));
        var e=new Engine(Db,roots,e5);
        foreach (var c in roots) Assert.Equal(1,(await e.Reconcile(c.Id)).Updated);
        Assert.Equal("notes.md",e.Search(new("Arbeiten von zu Hause","semantic")).Results[0].Path);
        Assert.Equal("Food.txt",e.Search(new("Tomaten zum Abendessen","semantic")).Results[0].Path);
    }
}
