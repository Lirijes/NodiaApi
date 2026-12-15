using System.Text.RegularExpressions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using NodiaApi.Storage;
using NodiaApi.Tests.Infrastructure;

namespace NodiaApi.Tests;

/// <summary>
/// Konfigurationsskydd för dokumentlagringen: secret key får aldrig hamna i incheckade filer,
/// och testerna får aldrig prata med en riktig Supabase Storage.
/// </summary>
[Collection(ApiCollection.Name)]
public partial class StorageSecurityTests(NodiaApiFactory factory)
{
    // Filer som checkas in och som någon kan frestas att lägga nyckeln i.
    private static readonly string[] CommittedConfigFiles =
        ["appsettings.json", "appsettings.Development.json", "compose.yaml", "NodiaApi.http"];

    [GeneratedRegex(@"sb_secret_|service_role|""SecretKey""\s*:", RegexOptions.IgnoreCase)]
    private static partial Regex SecretPattern();

    [Fact]
    public void Committed_config_files_contain_no_supabase_secret_key()
    {
        var root = FindRepositoryRoot();

        foreach (var file in CommittedConfigFiles)
        {
            var path = Path.Combine(root, file);
            if (!File.Exists(path))
                continue;

            Assert.False(SecretPattern().IsMatch(File.ReadAllText(path)),
                $"{file} looks like it contains a Supabase secret key. Use user-secrets instead.");
        }
    }

    [Fact]
    public void Tests_use_in_memory_storage_and_never_supabase()
    {
        var storage = factory.Services.GetRequiredService<IDocumentStorage>();

        Assert.Same(factory.Storage, storage);
    }

    [Fact]
    public void Storage_options_are_validated_by_the_application()
    {
        // Program.cs registrerar valideringen, så en saknad/fel nyckel stoppas vid första användning.
        var validators = factory.Services.GetServices<IValidateOptions<SupabaseStorageOptions>>();

        Assert.Contains(validators, v => v is SupabaseStorageOptionsValidator);
    }

    [Fact]
    public void The_application_has_no_secret_key_in_the_test_environment()
    {
        // user-secrets laddas bara i Development – testerna kan aldrig se den riktiga nyckeln.
        var options = factory.Services.GetRequiredService<IOptionsMonitor<SupabaseStorageOptions>>();

        var ex = Assert.Throws<OptionsValidationException>(() => options.CurrentValue);
        Assert.Contains("SecretKey is missing", ex.Message);
    }

    private static string FindRepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "NodiaApi.csproj")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("Could not find NodiaApi.csproj.");
    }
}
