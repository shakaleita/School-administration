#:sdk Microsoft.NET.Sdk.Web
#:project ../src/DS9.Domain/DS9.Domain.csproj
#:property PublishAot=false
#:property Nullable=enable
#:property TreatWarningsAsErrors=true
using System.Globalization;
using System.Text.Json;
using DS9.Domain;

return Entry.Run(args);

internal static class Entry
{
    public static int Run(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        CultureInfo.CurrentUICulture = CultureInfo.InvariantCulture;
        try
        {
            if(args.Length==2 && args[0]=="--verify-backup") { Console.WriteLine($"PASS: {Recovery.Verify(args[1])} operations replayed in isolation; no workspace changed."); return 0; }
            if (args.Length == 1 && args[0] == "--tour") return GuidedTour.Print();
            if (args.Length == 1 && args[0] == "--web-self-test") { WebShell.Test().GetAwaiter().GetResult(); WebShell.TestBatch().GetAwaiter().GetResult(); return 0; }
            if (args.Length == 1 && args[0] == "--self-test")
            {
                var temp = Directory.CreateTempSubdirectory("ds9-check-");
                try
                {
                    Batch.Test();
                    using (var app = new Journal(temp.FullName))
                    {
                        bool locked=false;
                        try { using var conflicting = new Journal(temp.FullName); }
                        catch(IOException) { locked=true; }
                        if(!locked) throw new Exception("Duplicate local session was not rejected");
                        foreach (var command in DomainSession.Scenario) app.Execute(command);
                        var previous = app.Count;
                        var rejected = false;
                        try { app.Execute(DomainSession.Rejected); }
                        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or OverflowException) { rejected = true; }
                        if (!rejected || app.Count != previous) throw new Exception("Invalid command changed history");
                        if (app.Execute(DomainSession.Query) != DomainSession.Expected) throw new Exception("Unexpected state");
                        Recovery.Test(temp.FullName,app.CopyOperations());
                    }
                    using (var restored = new Journal(temp.FullName))
                    {
                        if (restored.Count == 0 || restored.Execute(DomainSession.Query) != DomainSession.Expected) throw new Exception("Restart state mismatch");
                    }
                    var corrupted=Path.Combine(temp.FullName,"journal-v1.json");
                    File.WriteAllText(corrupted,"{ invalid");
                    bool stopped=false;
                    try { using var invalid = new Journal(temp.FullName); }
                    catch(JsonException) { stopped=true; }
                    if(!stopped||File.ReadAllText(corrupted)!="{ invalid")throw new Exception("Corrupt journal was not preserved and rejected");
                    Console.WriteLine("PASS: exclusive session, command validation, rejected mutation, durable restart, corrupt journal fails closed");
                    return 0;
                }
                finally { temp.Delete(true); }
            }
            if (args.Length != 0 && !(args.Length == 1 && args[0] == "--web") && !(args.Length==2 && (args[0]=="--backup" || args[0]=="--plan")) && !(args.Length==3 && args[0]=="--apply")) { Console.Error.WriteLine("Usage: dotnet run --file app/DS9.cs [-- --web | --tour | --self-test | --web-self-test | --backup FILE | --verify-backup FILE | --plan FILE | --apply FILE PLAN_SHA256]"); return 2; }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local)) throw new InvalidOperationException("Local data directory unavailable");
            var directory = Path.Combine(local, "DigitalSolution9", DomainSession.Slug);
            using var journal = new Journal(directory);
            if(args.Length>=2 && args[0] is "--plan" or "--apply") {
                var commands=Batch.Read(args[1]);
                var plan=journal.Plan(commands);
                if(args[0]=="--apply") { journal.ApplyPlan(commands,args[2]); Console.WriteLine("Committed atomically: "+commands.Length+" operations."); }
                else { Console.WriteLine(JsonSerializer.Serialize(plan,new JsonSerializerOptions{WriteIndented=true})); Console.WriteLine("Preview only. Apply with the displayed PlanSha256."); }
                return 0;
            }
            if(args.Length==2) { Recovery.Export(args[1],journal.CopyOperations(),directory); Console.WriteLine("Recovery copy created. Keep it private; verify it separately."); return 0; }
            if(args.Length==1) { Console.WriteLine("Data directory: "+directory); WebShell.Run(journal); return 0; }
            Console.WriteLine("DS9 | " + DomainSession.Title + " | Local demo");
            Console.WriteLine("Synthetic identifiers only. No real patient, pupil, employee or financial information.");
            Console.WriteLine("Data directory: " + directory);
            Console.WriteLine("Commands: help, history, exit");
            while (true)
            {
                Console.Write("ds9> ");
                var line = Console.ReadLine();
                if (line is null || line.Trim() == "exit") return 0;
                try
                {
                    if (line.Trim() == "help") Console.WriteLine(DomainSession.Help);
                    else if (line.Trim() == "history" && DomainSession.Slug != "school-administration") Console.WriteLine("Committed operations: " + journal.Count);
                    else Console.WriteLine(journal.Execute(line));
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or OverflowException)
                { Console.WriteLine("Rejected: " + e.Message); }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException or ArgumentException or InvalidOperationException or FormatException or OverflowException)
        { Console.Error.WriteLine("Application stopped safely: " + e.Message); return 1; }
    }
}

internal sealed class Journal : IDisposable
{
    private const int Limit = 2000;
    private const int MaxBytes = 2_000_000;
    private readonly string path;
    private readonly FileStream lease;
    private List<string> entries;
    public int Count => entries.Count;
    public string[] CopyOperations()=>entries.ToArray();
    public string[] Recent() => entries.TakeLast(12).Reverse().ToArray();
    public Journal(string directory)
    {
        Directory.CreateDirectory(directory);
        if ((File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0) throw new IOException("Data directory must not be a link");
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        path = Path.Combine(directory, "journal-v1.json");
        var lockPath = Path.Combine(directory, "app.lock");
        if (File.Exists(lockPath) && (File.GetAttributes(lockPath) & FileAttributes.ReparsePoint) != 0) throw new IOException("Unexpected lock link");
        lease = new FileStream(lockPath, Options(FileMode.OpenOrCreate, FileShare.None));
        try
        {
            if (File.Exists(path))
            {
                if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0 || new FileInfo(path).Length > MaxBytes) throw new IOException("Invalid journal file");
                entries = JsonSerializer.Deserialize<List<string>>(File.ReadAllBytes(path)) ?? throw new JsonException("Journal is empty");
            }
            else entries = [];
            if (entries.Count > Limit) throw new IOException("Journal exceeds operation limit");
            _ = Replay();
        }
        catch { lease.Dispose(); throw; }
    }
    private static FileStreamOptions Options(FileMode mode, FileShare share)
    {
        var o = new FileStreamOptions { Mode = mode, Access = FileAccess.ReadWrite, Share = share };
        if (!OperatingSystem.IsWindows()) o.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return o;
    }
    private DomainSession Replay()
    {
        var state = new DomainSession();
        foreach (var line in entries)
            if (!state.Apply(Fields.Parse(line)).Mutation) throw new IOException("Invalid journal operation");
        return state;
    }
    public string Execute(string line)
    {
        var fields = Fields.Parse(line);
        var state = Replay();
        var result = state.Apply(fields);
        if (!result.Mutation) return result.Message;
        if (entries.Count >= Limit) throw new InvalidOperationException("Local journal capacity reached");
        var candidate = new List<string>(entries) { line.Trim() };
        Persist(candidate);
        return result.Message;
    }
    private void Persist(List<string> candidate)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(candidate);
        if (bytes.Length > MaxBytes) throw new InvalidOperationException("Journal capacity reached");
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, Options(FileMode.CreateNew, FileShare.None)))
            { file.Write(bytes); file.Flush(flushToDisk: true); }
            File.Move(temp, path, overwrite: true);
            entries = candidate;
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public BatchPlan Plan(string[] commands)
    {
        if(commands.Length is <1 or >100 || entries.Count+commands.Length>Limit)
            throw new ArgumentException("Batch must contain 1 to 100 operations within journal capacity");
        var state=Replay();
        var candidate=new List<string>(entries);
        var messages=new List<string>();
        for(int i=0;i<commands.Length;i++)
        {
            try
            {
                var result=state.Apply(Fields.Parse(commands[i]));
                if(!result.Mutation)throw new InvalidOperationException("Only new mutating operations are allowed");
                candidate.Add(commands[i].Trim());
                messages.Add(result.Message);
            }
            catch(Exception e) when(e is ArgumentException or InvalidOperationException or FormatException or OverflowException)
            {throw new InvalidOperationException($"Batch operation {i+1} rejected: {e.Message}",e);}
        }
        if(JsonSerializer.SerializeToUtf8Bytes(candidate).Length>MaxBytes)throw new InvalidOperationException("Journal capacity reached");
        string digest=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new {schema="ds9-batch/v1",domain=DomainSession.Slug,baseEntries=entries,commands})));
        return new BatchPlan(entries.Count,commands.Length,digest,messages.ToArray());
    }
    public void ApplyPlan(string[] commands,string expected)
    {
        var plan=Plan(commands);
        if(!string.Equals(plan.PlanSha256,expected,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Plan changed; preview again before applying");
        Persist(new List<string>(entries.Concat(commands.Select(s=>s.Trim()))));
    }
    public void Dispose() => lease.Dispose();
}

internal sealed record BatchPlan(int ExistingOperations,int NewOperations,string PlanSha256,string[] Results);
internal static class Batch
{
    public static string[] Read(string file)
    {
        var info=new FileInfo(file);
        if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0||info.Length>128_000)throw new IOException("Invalid batch file");
        using var stream=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>128_000)throw new IOException("Batch exceeds size limit");
        var bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new IOException("Batch changed during read");
        return JsonSerializer.Deserialize<string[]>(bytes)??throw new JsonException("Expected a JSON array of command strings");
    }
    public static void Test()
    {
        var temp=Directory.CreateTempSubdirectory("ds9-batch-");
        try
        {
            var file=Path.Combine(temp.FullName,"journal-v1.json");
            using(var j=new Journal(temp.FullName))
            {
                bool rejected=false;
                try{j.Plan([..DomainSession.Scenario,DomainSession.Rejected]);}catch(InvalidOperationException){rejected=true;}
                if(!rejected||j.Count!=0||File.Exists(file))throw new Exception("Failed batch changed journal");
                var plan=j.Plan(DomainSession.Scenario);
                if(j.Count!=0||File.Exists(file))throw new Exception("Preview wrote journal");
                rejected=false;
                try{j.ApplyPlan(DomainSession.Scenario,new string('0',64));}catch(InvalidOperationException){rejected=true;}
                if(!rejected||File.Exists(file))throw new Exception("Wrong plan accepted");
                j.ApplyPlan(DomainSession.Scenario,plan.PlanSha256);
                if(j.Count!=DomainSession.Scenario.Length||j.Execute(DomainSession.Query)!=DomainSession.Expected)throw new Exception("Batch final state mismatch");
                var before=File.ReadAllBytes(file);
                rejected=false;try{j.ApplyPlan(DomainSession.Scenario,plan.PlanSha256);}catch(InvalidOperationException){rejected=true;}
                if(!rejected||!before.SequenceEqual(File.ReadAllBytes(file)))throw new Exception("Repeated plan altered journal");
                rejected=false;try{j.Plan([DomainSession.Query]);}catch(InvalidOperationException){rejected=true;}
                if(!rejected)throw new Exception("Read-only batch accepted");
            }
            using var restored=new Journal(temp.FullName);
            if(restored.Execute(DomainSession.Query)!=DomainSession.Expected)throw new Exception("Batch restart mismatch");
        }
        finally{temp.Delete(true);}
    }
}

internal static class Fields
{
    public static string[] Parse(string line)
    {
        if (line is null || line.Length == 0 || line.Length > 500 || line.Any(char.IsControl)) throw new ArgumentException("Invalid command length or characters");
        var a = line.Split('|', StringSplitOptions.TrimEntries);
        if (a.Length > 12 || a.Any(s => s.Length == 0 || s.Length > 100)) throw new ArgumentException("Invalid fields");
        a[0] = a[0].ToLowerInvariant();
        return a;
    }
    public static void Need(string[] a, int count) { if (a.Length != count) throw new ArgumentException("Incorrect field count; type help"); }
    public static string Id(string value)
    {
        if (value.Length > 40 || value.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not '-' and not '_' and not '.')) throw new ArgumentException("Use synthetic identifiers: letters, digits, dot, dash, underscore");
        return value.ToUpperInvariant();
    }
    public static int Int(string value) => int.Parse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    public static decimal Money(string value) => decimal.Parse(value, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
    public static DateOnly Day(string value) => DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);
    public static DateTimeOffset Instant(string value) => DateTimeOffset.ParseExact(value, "yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal);
    public static Guid GuidId(string value) => Guid.ParseExact(value, "D");
    public static T EnumValue<T>(string value) where T:struct,Enum
    { if (!Enum.TryParse<T>(value,true,out var result) || !Enum.IsDefined(result) || !Enum.GetNames<T>().Any(n=>string.Equals(n,value,StringComparison.OrdinalIgnoreCase))) throw new ArgumentException("Unknown status"); return result; }
}

internal sealed record Result(bool Mutation,string Message);


internal static class WebShell
{
    private static string H(string s) => System.Net.WebUtility.HtmlEncode(s);
    private static string Token() => Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
    private static bool Equal(string candidate,string token)
    {
        if (candidate.Length != token.Length) return false;
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(candidate), System.Text.Encoding.UTF8.GetBytes(token));
    }
    private static WebApplication Build(Journal journal,string token)
    {
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { Args = [], EnvironmentName = "Production" });
        builder.Logging.ClearProviders();
        builder.Services.Configure<Microsoft.AspNetCore.Http.Features.FormOptions>(o=>{o.ValueCountLimit=16;o.KeyLengthLimit=32;o.ValueLengthLimit=8192;});
        builder.WebHost.ConfigureKestrel(o => { o.AddServerHeader=false; o.Listen(System.Net.IPAddress.Loopback,0); o.Limits.MaxRequestBodySize=32768; });
        var app=builder.Build();
        long version=0;
        app.Use(async (context,next) =>
        {
            var request=context.Request;
            var headers=context.Response.Headers;
            headers["Cache-Control"]="no-store";
            headers["Pragma"]="no-cache";
            headers["X-Content-Type-Options"]="nosniff";
            headers["X-Frame-Options"]="DENY";
            headers["Referrer-Policy"]="no-referrer";
            headers["Content-Security-Policy"]="default-src 'none'; style-src 'unsafe-inline'; form-action 'self'; base-uri 'none'; frame-ancestors 'none'";
            if(request.Host.Host!="127.0.0.1"||request.Host.Port!=context.Connection.LocalPort||context.Connection.RemoteIpAddress is not { } ip||!System.Net.IPAddress.IsLoopback(ip))
            { context.Response.StatusCode=403; return; }
            var origin=request.Headers["Origin"].ToString();
            if((origin.Length>0 && origin!="http://"+request.Host.Value)||request.Headers["Sec-Fetch-Site"].ToString()=="cross-site")
            { context.Response.StatusCode=403; return; }
            await next();
        });
        app.MapGet("/",()=>Results.Content(Page(null,0,null,false,[]),"text/html; charset=utf-8"));
        app.MapGet("/tour",()=>Results.Content(GuidedTour.Html(),"text/html; charset=utf-8"));
        app.MapPost("/login",async (HttpContext context)=>
        {
            if(!string.Equals(context.Request.ContentType?.Split(';')[0].Trim(),"application/x-www-form-urlencoded",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(415);
            var form=await context.Request.ReadFormAsync();
            if(form["token"].Count!=1||!Equal(form["token"].ToString(),token))return Results.StatusCode(403);
            lock(journal){ version=checked(version+1); return Results.Content(Page(token,journal.Count,null,false,journal.Recent(),version),"text/html; charset=utf-8"); }
        });
        app.MapPost("/run",async (HttpContext context)=>
        {
            if(!string.Equals(context.Request.ContentType?.Split(';')[0].Trim(),"application/x-www-form-urlencoded",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(415);
            var form=await context.Request.ReadFormAsync();
            if(form["token"].Count!=1||!Equal(form["token"].ToString(),token))return Results.StatusCode(403);
            lock(journal)
            {
                if(form["nonce"].Count!=1||form["nonce"].ToString()!=version.ToString(CultureInfo.InvariantCulture)||version==0)return Results.StatusCode(409);
                version=checked(version+1);
                string message; bool error=false;
                try
                {
                    if(form["op"].Count!=1)throw new ArgumentException("One operation required");
                    var op=form["op"].ToString();
                    var spec=Specs().SingleOrDefault(x=>x[0]==op)??throw new ArgumentException("Unknown operation");
                    var pieces=new List<string>{op};
                    for(var i=1;i<spec.Length;i++)
                    {
                        var value=form["arg"+i].ToString();
                        if(form["arg"+i].Count!=1||value.Contains('|'))throw new ArgumentException("Invalid field");
                        if(i==spec.Length-1&&spec[i].EndsWith("-optional",StringComparison.Ordinal)&&string.IsNullOrWhiteSpace(value))break;
                        pieces.Add(value);
                    }
                    string command=string.Join("|",pieces);
                    message=journal.Execute(command);
                }
                catch(Exception e) when(e is ArgumentException or InvalidOperationException or FormatException or OverflowException)
                {message="Rejected: "+e.Message;error=true;}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                {message="Storage operation failed. Stop the application and inspect the local data directory.";error=true;}
                return Results.Content(Page(token,journal.Count,message,error,journal.Recent(),version),"text/html; charset=utf-8");
            }
        });
        app.MapPost("/batch",async (HttpContext context)=>
        {
            if(!string.Equals(context.Request.ContentType?.Split(';')[0].Trim(),"application/x-www-form-urlencoded",StringComparison.OrdinalIgnoreCase))return Results.StatusCode(415);
            var form=await context.Request.ReadFormAsync();
            if(form["token"].Count!=1||!Equal(form["token"].ToString(),token))return Results.StatusCode(403);
            lock(journal)
            {
                if(form["nonce"].Count!=1||form["nonce"].ToString()!=version.ToString(CultureInfo.InvariantCulture)||version==0)return Results.StatusCode(409);
                version=checked(version+1);
                string text=form["commands"].ToString();
                string? message=null; bool error=false; BatchPlan? preview=null;
                try
                {
                    if(form["commands"].Count!=1||text.Length>6000||form["mode"].Count!=1)throw new ArgumentException("Invalid batch form");
                    var commands=JsonSerializer.Deserialize<string[]>(text)??throw new JsonException("Expected a JSON array");
                    switch(form["mode"].ToString())
                    {
                        case "preview": preview=journal.Plan(commands); message="Preview only — no operations committed."; break;
                        case "commit":
                            if(form["digest"].Count!=1||form["digest"].ToString().Length!=64)throw new ArgumentException("Review digest required");
                            journal.ApplyPlan(commands,form["digest"].ToString());
                            message=$"Committed atomically: {commands.Length} operations.";text="";break;
                        default:throw new ArgumentException("Unknown batch action");
                    }
                }
                catch(Exception e) when(e is ArgumentException or InvalidOperationException or FormatException or OverflowException or JsonException)
                {message="Rejected: "+e.Message;error=true;}
                catch(Exception e) when(e is IOException or UnauthorizedAccessException)
                {message="Storage operation failed. Stop the application and inspect the local data directory.";error=true;}
                return Results.Content(Page(token,journal.Count,message,error,journal.Recent(),version,preview,text),"text/html; charset=utf-8");
            }
        });
        return app;
    }
    private static string[][] Specs()=>DomainSession.Help.Replace("id[|prerequisite]","id|prerequisite-optional",StringComparison.Ordinal)
        .Split(';',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries)
        .Select(x=>x.Split('|',StringSplitOptions.TrimEntries)).ToArray();
    private static string Page(string? token,int count,string? message,bool error,string[] recent,long version=0,BatchPlan? preview=null,string? batchText=null)
    {
        var b=new System.Text.StringBuilder();
        b.Append("""
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Digital Solution 9 | Local application</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#f3f6fa;color:#17263c;font:16px/1.55 system-ui,sans-serif}header{background:#101f36;color:white;padding:32px max(24px,calc((100vw - 1120px)/2))}header p{margin:0;color:#b9d2ef;font-size:13px;letter-spacing:1.5px}h1{font-size:clamp(26px,5vw,42px);margin:10px 0 0;line-height:1.12}main{max-width:1168px;margin:auto;padding:24px}h2{font-size:20px;margin:0 0 10px}h3{font-size:17px;margin:0 0 12px;text-transform:capitalize}.note{padding:15px;background:#e5eef8;border-left:4px solid #2866a4;margin-bottom:20px}.grid{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(100%,270px),1fr));gap:14px}.card{background:white;border:1px solid #d8e0eb;border-radius:10px;padding:20px;min-width:0}.result{background:#e9f4eb;border-left:4px solid #237849;padding:14px;margin:18px 0;overflow-wrap:anywhere}.error{background:#fff1ed;border-color:#a63824}label{display:block;font-weight:600;font-size:14px;margin-top:12px}input{width:100%;margin:5px 0 12px;padding:11px;border:1px solid #8c9bb0;border-radius:6px;font:inherit}button{border:0;border-radius:6px;background:#194f87;color:white;padding:11px 15px;font:inherit;font-weight:650;cursor:pointer}button:focus-visible,input:focus-visible,a:focus-visible{outline:3px solid #f4ad32;outline-offset:2px}code{overflow-wrap:anywhere}li{margin:7px 0}footer{margin:20px 0;color:#4c5c73;font-size:14px}a{color:#194f87}
</style></head><body><header><p>DIGITAL SOLUTION 9 / LOCAL WORKSPACE</p><h1>
""");
        b.Append(H(DomainSession.Title)).Append("</h1></header><main><div class=\"note\">Offline demonstration. Use synthetic identifiers only. Do not enter real personal, clinical, biometric or payment data.</div>");
        b.Append("<p><a href=\"/tour\">Try the guided engineering tour</a> — no account, no workspace data, live domain checks.</p>");
        if(token is null)
        {
            b.Append("<section class=\"card\"><h2>Open local workspace</h2><p>Copy the temporary access key from the terminal running the application.</p><form action=\"/login\" method=\"post\"><label for=\"key\">Access key</label><input id=\"key\" name=\"token\" type=\"password\" autocomplete=\"off\" required maxlength=\"64\"><button>Unlock</button></form></section>");
        }
        else
        {
            b.Append("<section class=\"card\"><h2>Workspace overview</h2><p>").Append(count).Append(" committed operations. Data is stored locally on this computer.</p></section>");
            if(message is not null)b.Append(error?"<p class=\"result error\" role=\"alert\">":"<p class=\"result\" role=\"status\">").Append(H(message)).Append("</p>");
            b.Append("<section class=\"card\" style=\"margin-top:20px\"><h2>Batch operations — review before commit</h2><p>Paste a JSON array of 1–100 mutating commands (up to 6,000 characters). Use the isolated tour for examples. Preview changes without writing business records.</p>");
            b.Append("<form method=\"post\" action=\"/batch\"><input type=\"hidden\" name=\"token\" value=\"").Append(H(token)).Append("\"><input type=\"hidden\" name=\"nonce\" value=\"").Append(version).Append("\"><input type=\"hidden\" name=\"mode\" value=\"preview\"><label for=\"batch-input\">JSON operations</label><textarea id=\"batch-input\" name=\"commands\" rows=\"6\" maxlength=\"6000\" required style=\"width:100%;font:14px monospace;padding:12px;border:1px solid #8c9bb0;border-radius:6px;resize:vertical\">").Append(H(batchText??"")).Append("</textarea><p><button>Preview batch</button></p></form>");
            if(preview is not null)
            {
                b.Append("<section aria-label=\"Reviewed batch\"><h3>Review ").Append(preview.NewOperations).Append(" operations</h3><p>Existing operations: ").Append(preview.ExistingOperations).Append("</p><ol>");
                foreach(var result in preview.Results)b.Append("<li>").Append(H(result)).Append("</li>");
                b.Append("</ol><p>Plan SHA-256: <code>").Append(H(preview.PlanSha256)).Append("</code></p>");
                b.Append("<form method=\"post\" action=\"/batch\"><input type=\"hidden\" name=\"token\" value=\"").Append(H(token)).Append("\"><input type=\"hidden\" name=\"nonce\" value=\"").Append(version).Append("\"><input type=\"hidden\" name=\"mode\" value=\"commit\"><input type=\"hidden\" name=\"digest\" value=\"").Append(H(preview.PlanSha256)).Append("\"><input type=\"hidden\" name=\"commands\" value=\"").Append(H(batchText??"")).Append("\"><button>Commit reviewed batch</button></form></section>");
            }
            b.Append("</section><h2 style=\"margin-top:22px\">Operations</h2><div class=\"grid\">");
            foreach(var spec in Specs())
            {
                b.Append("<section class=\"card\"><h3>").Append(H(spec[0])).Append("</h3><form method=\"post\" action=\"/run\"><input type=\"hidden\" name=\"token\" value=\"").Append(H(token)).Append("\"><input type=\"hidden\" name=\"nonce\" value=\"").Append(version).Append("\"><input type=\"hidden\" name=\"op\" value=\"").Append(H(spec[0])).Append("\">");
                for(int i=1;i<spec.Length;i++)
                {
                    string id=spec[0]+"-"+i;
                    b.Append("<label for=\"").Append(H(id)).Append("\">").Append(H(spec[i].Replace('-', ' '))).Append("</label><input id=\"").Append(H(id)).Append("\" name=\"arg").Append(i).Append("\" maxlength=\"100\" autocomplete=\"off\"").Append(spec[i].EndsWith("-optional",StringComparison.Ordinal)?"":" required").Append(">");
                }
                b.Append("<button type=\"submit\">").Append(H(spec[0])).Append("</button></form></section>");
            }
            b.Append("</div><section class=\"card\" style=\"margin-top:20px\"><h2>Recent committed operations</h2>");
            if(recent.Length==0)b.Append("<p>No operations yet.</p>");
            else { b.Append("<ol>");foreach(var line in recent)b.Append("<li><code>").Append(H(line)).Append("</code></li>");b.Append("</ol>"); }
            b.Append("</section>");
        }
        b.Append("<footer>DS9 .NET 10 · Single-user local workspace · Close the terminal to stop. No remote deployment.</footer></main></body></html>");
        return b.ToString();
    }
    public static void Run(Journal journal)
    {
        string token=Token();
        var app=Build(journal,token);
        app.Start();
        try
        {
            Console.WriteLine("Open "+app.Urls.Single()+" in your browser.");
            Console.WriteLine("Temporary access key: "+token);
            Console.WriteLine("Press Ctrl+C to stop. Do not share the key or use real data.");
            app.WaitForShutdown();
        }
        finally { app.DisposeAsync().AsTask().GetAwaiter().GetResult(); }
    }
    public static async Task TestBatch()
    {
        var temp=Directory.CreateTempSubdirectory("ds9-web-batch-");
        try
        {
            using var journal=new Journal(temp.FullName);
            string token=Token();
            await using var app=Build(journal,token);
            await app.StartAsync();
            try
            {
                using var client=new HttpClient(){BaseAddress=new Uri(app.Urls.Single())};
                using var login=await client.PostAsync("/login",new FormUrlEncodedContent(new Dictionary<string,string>{{"token",token}}));
                if(!login.IsSuccessStatusCode)throw new Exception("Batch login failed");
                string commands=JsonSerializer.Serialize(DomainSession.Scenario);
                async Task<HttpResponseMessage> Post(string key,int nonce,string mode,string digest="",string? payload=null)
                    =>await client.PostAsync("/batch",new FormUrlEncodedContent(new Dictionary<string,string>{{"token",key},{"nonce",nonce.ToString(CultureInfo.InvariantCulture)},{"mode",mode},{"commands",payload??commands},{"digest",digest}}));
                using(var denied=await Post("bad",1,"preview"))if((int)denied.StatusCode!=403)throw new Exception("Batch auth failed");
                using(var invalid=await Post(token,1,"preview",payload:"[null]"))
                    if(!(await invalid.Content.ReadAsStringAsync()).Contains("Rejected:",StringComparison.Ordinal)||journal.Count!=0)throw new Exception("Invalid batch accepted");
                using(var preview=await Post(token,2,"preview"))
                    if(!(await preview.Content.ReadAsStringAsync()).Contains("Commit reviewed batch",StringComparison.Ordinal)||journal.Count!=0)throw new Exception("Preview failed");
                var digest=journal.Plan(DomainSession.Scenario).PlanSha256;
                using(var stale=await Post(token,2,"commit",digest))if((int)stale.StatusCode!=409||journal.Count!=0)throw new Exception("Stale form accepted");
                using(var bad=await Post(token,3,"commit",new string('0',64)))
                    if(!(await bad.Content.ReadAsStringAsync()).Contains("Rejected:",StringComparison.Ordinal)||journal.Count!=0)throw new Exception("Bad digest accepted");
                using(var review=await Post(token,4,"preview"))if(!review.IsSuccessStatusCode)throw new Exception("Second preview failed");
                using(var applied=await Post(token,5,"commit",digest))
                    if(!(await applied.Content.ReadAsStringAsync()).Contains("Committed atomically:",StringComparison.Ordinal)||journal.Count!=DomainSession.Scenario.Length||journal.Execute(DomainSession.Query)!=DomainSession.Expected)throw new Exception("Batch commit failed");
                using(var repeat=await Post(token,5,"commit",digest))if((int)repeat.StatusCode!=409)throw new Exception("Batch replay accepted");
                Console.WriteLine("PASS: authenticated browser batch preview, rejected invalid input, stale form and digest protection, atomic commit");
            }
            finally{await app.StopAsync();}
        }
        finally{temp.Delete(true);}
    }
    public static async Task Test()
    {
        var temp=Directory.CreateTempSubdirectory("ds9-web-");
        try
        {
            using var journal=new Journal(temp.FullName);
            string token=Token();
            await using var app=Build(journal,token);
            await app.StartAsync();
            try
            {
                using var client=new HttpClient(new HttpClientHandler{AllowAutoRedirect=false}){BaseAddress=new Uri(app.Urls.Single())};
                using var login=await client.GetAsync("/");
                if(!login.IsSuccessStatusCode||!login.Headers.Contains("Content-Security-Policy")||(await login.Content.ReadAsStringAsync()).Contains(token,StringComparison.Ordinal))throw new Exception("Login boundary failed");
                using(var tour=await client.GetAsync("/tour"))
                    if(!tour.IsSuccessStatusCode||!(await tour.Content.ReadAsStringAsync()).Contains("PASS: expected scenario result verified",StringComparison.Ordinal)||journal.Count!=0)throw new Exception("Isolated tour failed");
                long nonce=1;
                using(var signedIn=await client.PostAsync("/login",new FormUrlEncodedContent(new Dictionary<string,string>{{"token",token}})))
                    if(!signedIn.IsSuccessStatusCode||!(await signedIn.Content.ReadAsStringAsync()).Contains("name=\"nonce\" value=\"1\"",StringComparison.Ordinal))throw new Exception("Login form failed");
                async Task<HttpResponseMessage> Send(string key,string command,string? origin=null,string? host=null)
                {
                    var pieces=Fields.Parse(command);
                    var fields=new Dictionary<string,string>{{"token",key},{"nonce",nonce.ToString(CultureInfo.InvariantCulture)},{"op",pieces[0]}};
                    var spec=Specs().Single(x=>x[0]==pieces[0]);
                    for(int i=1;i<spec.Length;i++)fields.Add("arg"+i,i<pieces.Length?pieces[i]:"");
                    using var request=new HttpRequestMessage(HttpMethod.Post,"/run"){Content=new FormUrlEncodedContent(fields)};
                    if(origin is not null)request.Headers.Add("Origin",origin);
                    if(host is not null)request.Headers.Host=host;
                    return await client.SendAsync(request);
                }
                using(var denied=await Send("bad",DomainSession.Scenario[0]))
                    if((int)denied.StatusCode!=403||journal.Count!=0)throw new Exception("Unauthorized operation");
                using(var cross=await Send(token,DomainSession.Scenario[0],"https://example.invalid"))
                    if((int)cross.StatusCode!=403||journal.Count!=0)throw new Exception("Origin boundary failed");
                using(var host=await Send(token,DomainSession.Scenario[0],null,"example.invalid"))
                    if((int)host.StatusCode!=403||journal.Count!=0)throw new Exception("Host boundary failed");
                foreach(var line in DomainSession.Scenario)
                {
                    using var response=await Send(token,line);
                    if(!response.IsSuccessStatusCode||(await response.Content.ReadAsStringAsync()).Contains("Rejected:",StringComparison.Ordinal))throw new Exception("Expected successful command");
                    using(var replay=await Send(token,line)) if((int)replay.StatusCode!=409)throw new Exception("Browser replay was not rejected");
                    nonce++;
                }
                int count=journal.Count;
                using(var invalid=await Send(token,DomainSession.Rejected))
                    if(!(await invalid.Content.ReadAsStringAsync()).Contains("Rejected:",StringComparison.Ordinal)||journal.Count!=count)throw new Exception("Rejected operation committed");
                nonce++;
                using(var query=await Send(token,DomainSession.Query))
                    if(!(await query.Content.ReadAsStringAsync()).Contains(H(DomainSession.Expected),StringComparison.Ordinal))throw new Exception("Query mismatch");
                Console.WriteLine("PASS: loopback host/origin restrictions, temporary key, stale form replay, rejected mutation, browser workflow");
            }
            finally{await app.StopAsync();}
        }
        finally{temp.Delete(true);}
    }
}


internal static class GuidedTour
{
    internal sealed record Step(string Kind,string Command,string Result);
    public static IReadOnlyList<Step> Run()
    {
        var state=new DomainSession();
        var steps=new List<Step>();
        foreach(var command in DomainSession.Scenario)
        {
            var result=state.Apply(Fields.Parse(command));
            if(!result.Mutation)throw new InvalidOperationException("Expected a committed scenario operation");
            steps.Add(new("Accepted",command,result.Message));
        }
        var before=state.Apply(Fields.Parse(DomainSession.Query));
        if(before.Mutation||before.Message!=DomainSession.Expected)throw new InvalidOperationException("Scenario state mismatch");
        bool rejected=false;
        try { state.Apply(Fields.Parse(DomainSession.Rejected)); }
        catch(Exception e) when(e is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        { rejected=true;steps.Add(new("Rejected",DomainSession.Rejected,e.Message)); }
        if(!rejected)throw new InvalidOperationException("Expected rejection did not occur");
        var after=state.Apply(Fields.Parse(DomainSession.Query));
        if(after.Mutation||after.Message!=before.Message)throw new InvalidOperationException("Rejected operation changed the expected state");
        steps.Add(new("Verified",DomainSession.Query,after.Message));
        return steps;
    }
    public static int Print()
    {
        Console.WriteLine("DS9 | "+DomainSession.Title+" | Guided engineering tour");
        Console.WriteLine("Fresh in-memory synthetic scenario. No local journal opened or written.");
        foreach(var step in Run())Console.WriteLine($"{step.Kind,-9} {step.Command} => {step.Result}");
        Console.WriteLine("PASS: scenario, rejection and expected query result");
        return 0;
    }
    public static string Html()
    {
        static string H(string s)=>System.Net.WebUtility.HtmlEncode(s);
        var steps=Run();
        var b=new System.Text.StringBuilder();
        b.Append("""
<!doctype html><html lang="en"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1"><title>DS9 | Guided engineering tour</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#f3f6fa;color:#17263c;font:16px/1.55 system-ui,sans-serif}header{background:#101f36;color:white;padding:32px max(24px,calc((100vw - 1000px)/2))}header p{margin:0;color:#b9d2ef;font-size:13px;letter-spacing:1.5px}h1{font-size:clamp(26px,5vw,42px);line-height:1.12;margin:10px 0}main{max-width:1048px;margin:auto;padding:24px}.card{background:white;border:1px solid #d8e0eb;border-radius:10px;padding:18px;margin-bottom:12px;overflow-wrap:anywhere}.label{font-size:13px;font-weight:700;text-transform:uppercase;color:#194f87}.rejected{border-left:5px solid #a63824}.verified{border-left:5px solid #237849}code{display:block;background:#eef3f9;padding:12px;border-radius:5px;margin:8px 0;overflow-wrap:anywhere}a{color:#194f87}a:focus-visible{outline:3px solid #f4ad32;outline-offset:2px}
</style></head><body><header><p>DIGITAL SOLUTION 9 / ENGINEERING TOUR</p><h1>
""").Append(H(DomainSession.Title)).Append("</h1></header><main><p><a href=\"/\">Back to local workspace</a></p><h2>See the rule engine work</h2><p>These results are executed live against a fresh in-memory domain session. No local workspace data is read or changed.</p>");
        foreach(var step in steps)
        {
            string cls=step.Kind=="Rejected"?"card rejected":step.Kind=="Verified"?"card verified":"card";
            b.Append("<section class=\"").Append(cls).Append("\"><div class=\"label\">").Append(H(step.Kind)).Append("</div><code>").Append(H(step.Command)).Append("</code><p>").Append(H(step.Result)).Append("</p></section>");
        }
        b.Append("<section class=\"card verified\"><h2>PASS: expected scenario result verified</h2><p>A representative workflow and rejection were exercised. This is not a comprehensive security or production certification.</p></section></main></body></html>");
        return b.ToString();
    }
}


internal sealed record RecoveryCapsule(string Schema,string Domain,string CreatedUtc,string[] Operations,string Sha256);

internal static class Recovery
{
    private const string Schema="ds9-local-recovery/v1";
    private const int MaxSize=4_000_000;
    private static string Digest(string domain,string[] entries) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            JsonSerializer.SerializeToUtf8Bytes(new { schema=Schema, domain, operations=entries })));
    public static void Export(string destination,string[] entries,string workspace)
    {
        var full=Path.GetFullPath(destination);
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(workspace));
        if(string.Equals(full,root,StringComparison.OrdinalIgnoreCase)||
           full.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Save recovery copies outside the active workspace");
        var parent=Path.GetDirectoryName(full)??throw new ArgumentException("Destination parent required");
        if(!Directory.Exists(parent)||(File.GetAttributes(parent)&FileAttributes.ReparsePoint)!=0)
            throw new IOException("Choose an existing ordinary destination directory");
        var capsule=new RecoveryCapsule(Schema,DomainSession.Slug,DateTimeOffset.UtcNow.ToString("O"),entries,Digest(DomainSession.Slug,entries));
        var bytes=JsonSerializer.SerializeToUtf8Bytes(capsule);
        if(bytes.Length>MaxSize)throw new IOException("Recovery copy exceeds limit");
        var options=new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.Write,Share=FileShare.None};
        if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
        // Keep incomplete writes away from the requested recovery filename.
        var staged=Path.Combine(parent,Path.GetRandomFileName());
        var created=false;
        try
        {
            using(var stream=new FileStream(staged,options))
            {
                created=true;
                stream.Write(bytes);
                stream.Flush(true);
            }
            File.Move(staged,full,overwrite:false);
            created=false;
        }
        finally
        {
            if(created)File.Delete(staged);
        }
    }
    public static int Verify(string source)
    {
        var info=new FileInfo(source);
        if(!info.Exists||(info.Attributes&FileAttributes.ReparsePoint)!=0||info.Length>MaxSize)
            throw new IOException("Invalid recovery file");
        using var stream=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>MaxSize)throw new IOException("Recovery file exceeds limit");
        var bytes=new byte[checked((int)stream.Length)];
        stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new IOException("Recovery file changed during read");
        var capsule=JsonSerializer.Deserialize<RecoveryCapsule>(bytes)??throw new JsonException("Missing recovery document");
        if(capsule.Schema!=Schema||capsule.Domain!=DomainSession.Slug||capsule.Operations is null||capsule.Operations.Length>2000||capsule.Sha256 is null||
           !string.Equals(capsule.Sha256,Digest(capsule.Domain,capsule.Operations),StringComparison.Ordinal))
            throw new InvalidOperationException("Recovery schema, domain or checksum mismatch");
        var state=new DomainSession();
        foreach(var line in capsule.Operations)
            if(!state.Apply(Fields.Parse(line)).Mutation)throw new InvalidOperationException("Recovery contains a non-mutating operation");
        return capsule.Operations.Length;
    }
    public static void Test(string directory,string[] entries)
    {
        var outside=Directory.CreateTempSubdirectory("ds9-recovery-");
        try
        {
            var file=Path.Combine(outside.FullName,"copy.json");
            Export(file,entries,directory);
            if(Verify(file)!=entries.Length)throw new Exception("Recovery replay mismatch");
            bool refused=false;
            try{Export(file,entries,directory);}catch(IOException){refused=true;}
            if(!refused)throw new Exception("Recovery overwrite allowed");
            if(Directory.GetFiles(outside.FullName).Length!=1 || Verify(file)!=entries.Length)
                throw new Exception("Failed export left debris or damaged the original");
            refused=false;
            try{Export(Path.Combine(directory,"forbidden.json"),entries,directory);}catch(ArgumentException){refused=true;}
            if(!refused)throw new Exception("Recovery output inside workspace allowed");
            var data=JsonSerializer.Deserialize<RecoveryCapsule>(File.ReadAllBytes(file))!;
            File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(data with{Sha256=new string('0',64)}));
            refused=false;try{Verify(file);}catch(InvalidOperationException){refused=true;}
            if(!refused)throw new Exception("Damaged recovery accepted");
            File.WriteAllBytes(file,JsonSerializer.SerializeToUtf8Bytes(data with{Domain="other-domain"}));
            refused=false;try{Verify(file);}catch(InvalidOperationException){refused=true;}
            if(!refused)throw new Exception("Wrong-domain recovery accepted");
        }
        finally{outside.Delete(true);}
    }
}

// DOMAIN-ADAPTER
internal sealed class DomainSession {
public const string Slug="school-administration";public const string Title="School Administration";public const string Help="record|student|date|status ; correct|student|date|revision|status|reason ; history";public static string[] Scenario=>["record|S1|2027-01-01|Absent","correct|S1|2027-01-01|1|Excused|Demo correction"];public const string Rejected="correct|S1|2027-01-01|1|Present|Stale";public const string Query="history";public const string Expected="1 corrections";
private readonly Register register=new();
public Result Apply(string[] a){switch(a[0]){
case "record":Fields.Need(a,4);var e=register.Record(Fields.Id(a[1]),Fields.Day(a[2]),Fields.EnumValue<AttendanceStatus>(a[3]));return new(true,$"Revision {e.Revision}");
case "correct":Fields.Need(a,6);var c=register.Correct(Fields.Id(a[1]),Fields.Day(a[2]),Fields.Int(a[3]),Fields.EnumValue<AttendanceStatus>(a[4]),a[5]);return new(true,$"Revision {c.Revision}");
case "history":Fields.Need(a,1);return new(false,$"{register.History().Count} corrections");default:throw new ArgumentException("Unknown command");}}
}
