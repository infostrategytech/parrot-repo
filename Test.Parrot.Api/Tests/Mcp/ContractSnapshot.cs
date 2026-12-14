using System.Runtime.CompilerServices;

namespace Test.Parrot.Api.Tests.Mcp;

/// <summary>
/// Compares what a test produced with an approved copy kept beside the tests in Snapshots/, so a change to anything
/// another service depends on shows up as a failing test and a diff. To approve a deliberate change, run the tests
/// with PARROT_ACCEPT_SNAPSHOTS=1 and review the file's diff before committing it.
/// </summary>
internal static class ContractSnapshot
{
    private const string AcceptVariable = "PARROT_ACCEPT_SNAPSHOTS";

    public static void Match(string name, string actual, [CallerFilePath] string callerFile = "")
    {
        string folder = Path.Combine(Path.GetDirectoryName(callerFile)!, "Snapshots");
        string approvedPath = Path.Combine(folder, name);
        string received = Normalize(actual);

        if (Environment.GetEnvironmentVariable(AcceptVariable) == "1")
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(approvedPath, received);
            return;
        }

        string receivedPath = Path.Combine(Path.GetTempPath(), "parrot-snapshots", name);
        Directory.CreateDirectory(Path.GetDirectoryName(receivedPath)!);
        if (!File.Exists(approvedPath))
        {
            File.WriteAllText(receivedPath, received);
            Assert.Fail($"No approved snapshot {name}. What this run produced is in {receivedPath}. Review it, then run with {AcceptVariable}=1 to approve.");
        }

        string approved = Normalize(File.ReadAllText(approvedPath));
        if (approved == received)
        {
            return;
        }

        File.WriteAllText(receivedPath, received);
        string[] approvedLines = approved.Split('\n');
        string[] receivedLines = received.Split('\n');
        int line = 0;
        while (line < approvedLines.Length && line < receivedLines.Length && approvedLines[line] == receivedLines[line])
        {
            line++;
        }

        Assert.Fail(
            $"{name} changed at line {line + 1}.\n"
            + $"  approved: {(line < approvedLines.Length ? approvedLines[line].Trim() : "(end)")}\n"
            + $"  received: {(line < receivedLines.Length ? receivedLines[line].Trim() : "(end)")}\n"
            + $"Full output: {receivedPath}. If the change is meant, run with {AcceptVariable}=1 and review the diff.");
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd() + "\n";
}
