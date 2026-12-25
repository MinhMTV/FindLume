using Findlume.Core;
using Findlume.Web;
using Findlume.UI;
using Microsoft.AspNetCore.Http.HttpResults;
using System.Net;

var builder=WebApplication.CreateBuilder(args);
builder.WebHost.UseStaticWebAssets();
var cfg=builder.Configuration.GetSection("Findlume");
var home=builder.Environment.ContentRootPath;
var data=Path.GetFullPath(cfg["DataDirectory"]??"data",home);
var modelDir=Path.GetFullPath(cfg["ModelDirectory"]??"../../models",home);
var roots=cfg.GetSection("Roots").GetChildren()
    .Select(c=>new Collection(c.Key,Path.GetFullPath(c.Value!,home))).ToList();
if(roots.Count==0) roots.Add(new("demo",Path.GetFullPath("../../samples/demo",home)));
if(roots.Any(c=>!Directory.Exists(c.Root) || !System.Text.RegularExpressions.Regex.IsMatch(c.Id,@"^[A-Za-z0-9_-]{1,48}$")))
    throw new InvalidOperationException("Set Findlume__Roots__NAME to an existing folder.");
foreach(var root in roots)
{
    var rel=Path.GetRelativePath(root.Root,data);
    if (!Path.IsPathRooted(rel) && rel!=".." && !rel.StartsWith(".."+Path.DirectorySeparatorChar))
        throw new InvalidOperationException("Index must be outside watched folders.");
}
Directory.CreateDirectory(data);
using var exclusive=new FileStream(Path.Combine(data,"writer.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
using var model=File.Exists(Path.Combine(modelDir,"model.onnx"))?new E5(modelDir):null;
var engine=new Engine(Path.Combine(data,"findlume.db"),roots,model);
builder.Services.AddSingleton(engine);
builder.Services.AddSingleton<Worker>();
builder.Services.AddSingleton<IIndexCoordinator, WebIndexCoordinator>();
builder.Services.AddSingleton<IFileActions, WebFileActions>();
builder.Services.AddSingleton<ISourceManager, WebSourceManager>();
builder.Services.AddSingleton<ILocalRagAssistant, DisabledRagAssistant>();
builder.Services.AddSingleton<IRagModelManager, DisabledRagModelManager>();
builder.Services.AddHostedService(sp=>sp.GetRequiredService<Worker>());
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
var container=Environment.GetEnvironmentVariable("DOTNET_RUNNING_IN_CONTAINER")=="true";
builder.WebHost.UseUrls(container?"http://0.0.0.0:8080":"http://127.0.0.1:5187");
var app=builder.Build();
app.Use(async (ctx,next)=>{
    var request=ctx.Request;
    var origin=request.Headers.Origin.ToString();
    var invalidOrigin=origin.Length!=0 && !origin.Equals($"{request.Scheme}://{request.Host}",StringComparison.OrdinalIgnoreCase);
    if(request.Host.Host is not ("localhost" or "127.0.0.1" or "[::1]") || invalidOrigin ||
        request.Headers["Sec-Fetch-Site"]=="cross-site" ||
        (!container && ctx.Connection.RemoteIpAddress is {} ip && !IPAddress.IsLoopback(ip)))
    {ctx.Response.StatusCode=403;return;}
    ctx.Response.Headers.CacheControl="no-store";
    ctx.Response.Headers["X-Frame-Options"]="DENY";
    await next();
});
app.MapStaticAssets();
app.UseAntiforgery();
app.MapGet("/health/live",()=>Results.Ok());
app.MapGet("/health/ready",()=>engine.Stats());
var api=app.MapGroup("/api/v1");
api.AddEndpointFilter(async (c,next)=>c.HttpContext.Request.Headers["X-Findlume"]=="1"
    ? await next(c) : Results.StatusCode(403));
api.MapGet("/collections",()=>engine.Roots.Keys.ToArray());
api.MapGet("/status",(Worker w)=>new {index=engine.Stats(), jobs=w.Jobs});
api.MapGet("/jobs/{id:guid}",(Guid id,Worker w)=>w.Jobs.FirstOrDefault(x=>x.Id==id) is {} job? Results.Ok(job):Results.NotFound());
api.MapPost("/collections/{id}/index",(string id,Worker w)=>{
    if(!engine.Roots.ContainsKey(id))return Results.NotFound();
    var job=w.Queue(id);
    return Results.Accepted($"/api/v1/jobs/{job.Id}",job);
});
api.MapPost("/search",(Request req,CancellationToken ct,Worker w)=>{
    try {var res=engine.Search(req,ct);return Results.Ok(new {res.ModeUsed,res.Notice,res.Results,
        indexComplete=w.Jobs.Length==roots.Count && w.Jobs.All(x=>x.State=="ready")});}
    catch(ArgumentException){return Results.BadRequest("Invalid query or filters.");}
    catch(InvalidOperationException){return Results.Conflict("Semantic model unavailable.");}
});
api.MapGet("/documents/{id}/passages",(string id,string? collection,int? offset)=>{
    var pages=engine.Read(id,collection,offset??0);
    return pages.Length==0?Results.NotFound():Results.Ok(pages);
});
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
