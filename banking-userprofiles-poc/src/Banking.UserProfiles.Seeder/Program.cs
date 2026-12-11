using Banking.UserProfiles.Persistence.Sqlite;

// Usage: Seeder [--db <path>] [--users 100000] [--seed 42] [--json <file>]
// The connection string can also come from ConnectionStrings__UserProfiles.
string? Arg(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

var cs = Environment.GetEnvironmentVariable("ConnectionStrings__UserProfiles")
         ?? $"Data Source={Arg("--db") ?? "data/userprofiles.db"};Default Timeout=15";
var users = int.Parse(Arg("--users") ?? "100000");
var seed = int.Parse(Arg("--seed") ?? "42");

var dir = Path.GetDirectoryName(new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(cs).DataSource);
if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

Console.WriteLine($"Seeding into: {cs}");
var sw = System.Diagnostics.Stopwatch.StartNew();
await SqliteSeeder.SeedAsync(cs, users, seed, Console.WriteLine);
Console.WriteLine($"Done in {sw.Elapsed.TotalSeconds:F1}s");

var json = Arg("--json");
if (json is not null)
{
    var n = await SqliteJsonExporter.ExportAsync(cs, json);
    Console.WriteLine($"Exported {n:N0} users to {json}");
}
