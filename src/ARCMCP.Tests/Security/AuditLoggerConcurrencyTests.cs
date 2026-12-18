using System.Diagnostics;
using System.Text;
using ARCMCP.Core.Security;
using Newtonsoft.Json.Linq;
using Xunit;

namespace ARCMCP.Tests.Security;

/// <summary>
/// Every open Revit file has its own router, and every Revit process its own add-in:
/// several AuditLogger instances append to the one audit.jsonl at the same time.
/// No entry may be lost, and the logger must never throw or stall its caller.
/// </summary>
public class AuditLoggerConcurrencyTests
{
    [Fact]
    public void ManyLoggers_WritingAtOnce_LoseNoEntry()
    {
        var path = NewPath();
        const int loggers = 8, perLogger = 150;
        try
        {
            using var start = new ManualResetEventSlim(false);
            var threads = Enumerable.Range(0, loggers).Select(i => new Thread(() =>
            {
                var logger = new AuditLogger(path); // its own instance, like one router per open file
                start.Wait();
                for (var n = 0; n < perLogger; n++)
                    logger.Log($"tool-{i}-{n}", "(no params)", success: true);
            })).ToList();
            threads.ForEach(t => t.Start());
            start.Set();
            threads.ForEach(t => t.Join());

            var tools = ToolsIn(path);
            Assert.Equal(loggers * perLogger, tools.Count);
            Assert.Equal(loggers * perLogger, tools.Distinct().Count());
        }
        finally { Delete(path); }
    }

    [Fact]
    public void AnotherProcessAppending_LosesNoEntryOfOurs()
    {
        var path = NewPath();
        const int ours = 300;
        try
        {
            // Stands in for a second Revit: it opens the file the same way and knows nothing of our gate.
            var stop = false;
            var foreignLines = 0;
            var foreign = new Thread(() =>
            {
                var line = Encoding.UTF8.GetBytes("{\"tool\":\"foreign\"}" + Environment.NewLine);
                while (!Volatile.Read(ref stop))
                {
                    try
                    {
                        using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read))
                            stream.Write(line, 0, line.Length);
                        foreignLines++;
                    }
                    catch (IOException) { /* we had the file: try again */ }
                    Thread.Yield();
                }
            });
            foreign.Start();
            var logger = new AuditLogger(path);
            for (var n = 0; n < ours; n++)
                logger.Log($"ours-{n}", "(no params)", success: true);
            Volatile.Write(ref stop, true);
            foreign.Join();
            logger.Log("ours-last", "(no params)", success: true); // an entry held back goes out with the next one

            var tools = ToolsIn(path);
            var mine = tools.Where(t => t.StartsWith("ours-")).ToList();
            Assert.Equal(ours + 1, mine.Count);
            Assert.Equal(ours + 1, mine.Distinct().Count());
            Assert.Equal(foreignLines, tools.Count(t => t == "foreign"));
        }
        finally { Delete(path); }
    }

    [Fact]
    public void EntryIsWritten_WhenAReaderHoldsTheFileForAMoment()
    {
        var path = NewPath();
        try
        {
            var logger = new AuditLogger(path);
            logger.Log("before", "(no params)", success: true);

            // A reader that does not share write access (File.ReadAllText, a text editor, a backup tool).
            var reader = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            var release = new Thread(() => { Thread.Sleep(150); reader.Dispose(); });
            release.Start();
            logger.Log("while-read", "(no params)", success: true);
            release.Join();

            Assert.Equal(new[] { "before", "while-read" }, ToolsIn(path));
        }
        finally { Delete(path); }
    }

    [Fact]
    public void LockedFile_NeverThrows_GivesUpQuickly_AndWritesTheEntriesLater()
    {
        var path = NewPath();
        try
        {
            var logger = new AuditLogger(path);
            using (new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                // The caller is a Revit tool call: it may wait a moment, never hang.
                var watch = Stopwatch.StartNew();
                logger.Log("locked-1", "(no params)", success: true);
                new AuditLogger(path).Log("locked-2", "(no params)", success: true);
                watch.Stop();
                Assert.InRange(watch.ElapsedMilliseconds, 0, 5000);
            }

            logger.Log("free", "(no params)", success: true);

            Assert.Equal(new[] { "locked-1", "locked-2", "free" }, ToolsIn(path));
        }
        finally { Delete(path); }
    }

    /// <summary>The tool name of every line; a line that is not one whole JSON object fails the test.</summary>
    private static List<string> ToolsIn(string path)
        => File.ReadAllLines(path).Select(l => (string?)JObject.Parse(l)["tool"] ?? "").ToList();

    private static string NewPath()
        => Path.Combine(Path.GetTempPath(), "audit-concurrent-" + Guid.NewGuid().ToString("N") + ".jsonl");

    private static void Delete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { /* temp file */ }
    }
}
