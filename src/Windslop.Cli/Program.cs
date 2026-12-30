using Windslop.Core;

// Command-line runner for the read-only scan.
//   Windslop.Cli                 prints the scan as JSON
//   Windslop.Cli --out <file>    writes the JSON to a file (used by the app for an administrator scan)
string? outFile = null;
for (var i = 0; i < args.Length; i++)
{
    if (args[i] == "--out" && i + 1 < args.Length) outFile = args[++i];
}

try
{
    var result = Scanner.Run(label => Console.Error.WriteLine(label + "..."));
    var json = Scanner.ToJson(result);
    if (outFile != null) ScanOutput.Write(outFile, json, result.Elevated);
    else Console.WriteLine(json);
    return 0;
}
catch (Exception e)
{
    Console.Error.WriteLine($"Scan failed: {e.Message}");
    return 1;
}
