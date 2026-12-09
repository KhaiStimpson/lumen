using Lumen.Domain;

namespace Lumen.Engine.Tests;

/// <summary>The motivating example: four workers use QueueClaimService, a new one queries the DbContext.</summary>
internal static class WorkerScenario
{
    public const string BaseSha = "1111111111111111111111111111111111111111";
    public const string HeadSha = "2222222222222222222222222222222222222222";
    public const string NewWorkerPath = "src/Workers/InvoiceRetryWorker.cs";
    public const string ExistingWorkerPath = "src/Workers/EmailWorker.cs";

    public static IPullRequestCheckout CreateCheckout(string root)
    {
        Dictionary<string, string> existing = new()
        {
            ["src/Infrastructure/QueueClaimService.cs"] = """
                namespace Acme.Infrastructure;
                public class QueueClaimService { public Task<object[]> ClaimNextAsync(string queue) => Task.FromResult(System.Array.Empty<object>()); }
                public class AppDbContext { }
                """,
        };

        // Unrelated classes, so "takes QueueClaimService" is distinctive to workers rather than universal.
        foreach (string name in new[] { "Invoice", "Customer", "Payment", "Tax", "Pricing", "Audit" })
        {
            existing[$"src/Services/{name}Service.cs"] = $$"""
                namespace Acme.Services;
                public sealed class {{name}}Service(AppDbContext db)
                {
                    public int Count() => 0;
                }
                """;
        }

        foreach (string name in new[] { "Email", "PaymentRetry", "SubscriptionCleanup", "Report" })
        {
            existing[$"src/Workers/{name}Worker.cs"] = $$"""
                namespace Acme.Workers;

                public sealed class {{name}}Worker : BackgroundService
                {
                    private readonly QueueClaimService _claims;

                    public {{name}}Worker(QueueClaimService claims)
                    {
                        _claims = claims;
                    }

                    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
                    {
                        var items = await _claims.ClaimNextAsync("{{name}}");
                    }
                }
                """;
        }

        Dictionary<string, string> added = new()
        {
            [NewWorkerPath] = """
                namespace Acme.Workers;

                public sealed class InvoiceRetryWorker : BackgroundService
                {
                    private readonly AppDbContext _context;

                    public InvoiceRetryWorker(AppDbContext context)
                    {
                        _context = context;
                    }

                    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
                    {
                        await Task.Delay(1000, stoppingToken);
                    }
                }
                """,
        };

        foreach ((string path, string text) in existing.Concat(added))
        {
            string full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
        }

        return new DirectoryCheckout(root, added);
    }
}
