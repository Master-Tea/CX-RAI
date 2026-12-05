using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using CX_RAI.Services;
using Newtonsoft.Json.Linq;
using Windows.Storage;

internal static class AgentFileToolsHarness
{
    private static int checks;
    private static void Check(bool ok, string label) { checks++; if (!ok) throw new Exception(label); }
    private static async Task Reject(Func<Task<string>> action, string label)
    {
        try { await action(); }
        catch (ArgumentException) { checks++; return; }
        catch (InvalidOperationException) { checks++; return; }
        catch (OperationCanceledException) { checks++; return; }
        throw new Exception(label);
    }

    public static int Main(string[] args)
    {
        try { Run(args[0]).GetAwaiter().GetResult(); return 0; }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static async Task Run(string directory)
    {
        Directory.CreateDirectory(Path.Combine(directory, "src"));
        Directory.CreateDirectory(Path.Combine(directory, "node_modules"));
        File.WriteAllText(Path.Combine(directory, ".gitignore"), "old\r\nsecond\r\n", new UTF8Encoding(true));
        File.WriteAllText(Path.Combine(directory, "src", "main.cs"), "one\nneedle\nthree\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(directory, "root.cs"), "needle\n", new UTF8Encoding(false));
        File.WriteAllText(Path.Combine(directory, "node_modules", "skip.cs"), "needle", new UTF8Encoding(false));
        var root = await StorageFolder.GetFolderFromPathAsync(directory);
        Func<string, JObject, Task<string>> execute = (name, input) => AgentFileTools.ExecuteAsync(name, input, root, CancellationToken.None);
        var read = JObject.Parse(await execute("read_code", new JObject { ["path"] = ".gitignore", ["limit"] = 1 }));
        Check(read.Value<string>("content") == "1: old\n" && read.Value<int>("next_line") == 2, "Exact dotfile read and paging");
        string revision = read.Value<string>("revision");
        var edit = new JObject { ["path"] = ".gitignore", ["revision"] = revision, ["old_text"] = "old\nsecond", ["new_text"] = "new\nsecond" };
        var changed = JObject.Parse(await execute("edit_code", edit));
        Check(changed.Value<bool>("success") && changed.Value<string>("revision") != revision, "Transactional edit returns new revision");
        byte[] expected = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes("new\r\nsecond\r\n")).ToArray();
        Check(File.ReadAllBytes(Path.Combine(directory, ".gitignore")).SequenceEqual(expected), "Transactional edit preserves BOM and CRLF bytes");
        await Reject(() => execute("edit_code", edit), "Stale revision rejected");
        Check(File.ReadAllBytes(Path.Combine(directory, ".gitignore")).SequenceEqual(expected), "Rejected edit leaves file intact");
        read = JObject.Parse(await execute("read_code", new JObject { ["path"] = ".gitignore" }));
        File.WriteAllText(Path.Combine(directory, ".gitignore"), "external change", new UTF8Encoding(false));
        edit["revision"] = read["revision"];
        await Reject(() => execute("edit_code", edit), "Concurrent external change rejected");
        Check(File.ReadAllText(Path.Combine(directory, ".gitignore")) == "external change", "External edit preserved");
        var files = JObject.Parse(await execute("find_files", new JObject { ["pattern"] = "**\\*.cs" }))["results"].Values<string>().ToArray();
        Check(files.Contains("root.cs") && files.Contains("src/main.cs") && !files.Any(path => path.Contains("node_modules")), "Recursive glob and dependency exclusion");
        var search = JObject.Parse(await execute("search_code", new JObject { ["pattern"] = "needle", ["include"] = "src/*.cs" }));
        Check(search["results"].Count() == 1 && search["results"][0].Value<int>("line") == 2, "Search includes source path and line number");
        Check(JObject.Parse(await execute("find_files", new JObject { ["pattern"] = "*.cs", ["limit"] = 1 })).Value<bool>("truncated"), "Result limit reported");
        foreach (string path in new[] { "../outside", "src/../root.cs", "/root.cs", "C:\\root.cs", "root.cs:stream", "src//main.cs", "src/./main.cs", "root.cs." })
            await Reject(() => execute("read_code", new JObject { ["path"] = path }), "Invalid path rejected: " + path);
        File.WriteAllBytes(Path.Combine(directory, "binary.dat"), new byte[] { 0, 1, 2 });
        await Reject(() => execute("read_code", new JObject { ["path"] = "binary.dat" }), "Binary file rejected");
        File.WriteAllBytes(Path.Combine(directory, "large.txt"), new byte[2 * 1024 * 1024 + 1]);
        await Reject(() => execute("read_code", new JObject { ["path"] = "large.txt" }), "Oversized file rejected before reading");
        var cancel = new CancellationTokenSource(); cancel.Cancel();
        await Reject(() => AgentFileTools.ExecuteAsync("edit_code", edit, root, cancel.Token), "Cancelled write rejected");
        Check(File.ReadAllText(Path.Combine(directory, ".gitignore")) == "external change", "Cancellation preserves source");
        Console.WriteLine("PASS: " + checks + " real Windows.Storage read/search/revision/transaction/path assertions; desktop execution does not verify installed UWP consent UI.");
    }
}
