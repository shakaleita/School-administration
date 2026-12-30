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
            if (args.Length == 1 && args[0] == "--self-test")
            {
                var temp = Directory.CreateTempSubdirectory("ds9-check-");
                try
                {
                    using (var app = new Journal(temp.FullName))
                    {
                        foreach (var command in DomainSession.Scenario) app.Execute(command);
                        var previous = app.Count;
                        var rejected = false;
                        try { app.Execute(DomainSession.Rejected); }
                        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or OverflowException) { rejected = true; }
                        if (!rejected || app.Count != previous) throw new Exception("Invalid command changed history");
                        if (app.Execute(DomainSession.Query) != DomainSession.Expected) throw new Exception("Unexpected state");
                    }
                    using (var restored = new Journal(temp.FullName))
                    {
                        if (restored.Count == 0 || restored.Execute(DomainSession.Query) != DomainSession.Expected) throw new Exception("Restart state mismatch");
                    }
                    Console.WriteLine("PASS: command validation, rejected mutation, durable restart");
                    return 0;
                }
                finally { temp.Delete(true); }
            }
            if (args.Length != 0) { Console.Error.WriteLine("Usage: dotnet run --file app/DS9.cs [-- --self-test]"); return 2; }
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(local)) throw new InvalidOperationException("Local data directory unavailable");
            var directory = Path.Combine(local, "DigitalSolution9", DomainSession.Slug);
            using var journal = new Journal(directory);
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
        return result.Message;
    }
    public void Dispose() => lease.Dispose();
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

// DOMAIN-ADAPTER
internal sealed class DomainSession {
public const string Slug="school-administration";public const string Title="School Administration";public const string Help="record|student|date|status ; correct|student|date|revision|status|reason ; history";public static string[] Scenario=>["record|S1|2027-01-01|Absent","correct|S1|2027-01-01|1|Excused|Demo correction"];public const string Rejected="correct|S1|2027-01-01|1|Present|Stale";public const string Query="history";public const string Expected="1 corrections";
private readonly Register register=new();
public Result Apply(string[] a){switch(a[0]){
case "record":Fields.Need(a,4);var e=register.Record(Fields.Id(a[1]),Fields.Day(a[2]),Fields.EnumValue<AttendanceStatus>(a[3]));return new(true,$"Revision {e.Revision}");
case "correct":Fields.Need(a,6);var c=register.Correct(Fields.Id(a[1]),Fields.Day(a[2]),Fields.Int(a[3]),Fields.EnumValue<AttendanceStatus>(a[4]),a[5]);return new(true,$"Revision {c.Revision}");
case "history":Fields.Need(a,1);return new(false,$"{register.History().Count} corrections");default:throw new ArgumentException("Unknown command");}}
}
