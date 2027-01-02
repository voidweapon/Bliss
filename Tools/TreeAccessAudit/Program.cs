using System.Text.Json;
using Microsoft.Build.Locator;

namespace TreeAccessAudit;

internal static class Program
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    internal static async Task<int> Main(string[] args)
    {
        string root = ".";
        string format = "text";
        bool fail = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--root" when i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal):
                    root = args[++i];
                    break;
                case "--format" when i + 1 < args.Length && args[i + 1] is "text" or "json":
                    format = args[++i];
                    break;
                case "--fail-on-uncovered":
                    fail = true;
                    break;
                default:
                    Console.Error.WriteLine("Usage: TreeAccessAudit [--root PATH] [--format text|json] [--fail-on-uncovered]");
                    return 2;
            }
        }

        try
        {
            root = Path.GetFullPath(root);
            if (!Directory.Exists(root))
                throw new DirectoryNotFoundException($"Audit root does not exist: {root}");
            if (Audit.isBlissCheckout(root) && !MSBuildLocator.IsRegistered)
                MSBuildLocator.RegisterDefaults();

            var report = await Audit.run(root);
            if (format == "json")
                Console.WriteLine(JsonSerializer.Serialize(report, JsonOptions));
            else
                report.writeText(Console.Out);
            return fail && report.Summary.Open + report.Summary.Unresolved + report.Summary.Denied > 0 ? 1 : 0;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            Console.Error.WriteLine(error.Message);
            return 2;
        }
    }
}
