using Microsoft.Extensions.Configuration;
using Parrot.Infrastructure.Notifications;
using Xunit;

namespace Test.Parrot.Api.Tests.Services.Notifications;

// Where the server finds its Firebase key: the JSON itself, or a file (the EC2 compose mounts the key file, or
// /dev/null when there isn't one, and that must read as "push off", not as a broken key).
public class FirebaseSettingsTests : IDisposable
{
    private readonly string _file = Path.GetTempFileName();

    public void Dispose() => File.Delete(_file);

    private static IConfiguration Config(string? json = null, string? path = null) => new ConfigurationBuilder()
        .AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Firebase:ServiceAccountJson"] = json,
            ["Firebase:ServiceAccountPath"] = path,
        })
        .Build();

    [Fact]
    public void Reads_the_key_file()
    {
        File.WriteAllText(_file, """{"type":"service_account"}""");

        Assert.Equal("""{"type":"service_account"}""", FirebaseSettings.ReadJson(Config(path: _file)));
    }

    [Fact]
    public void The_json_wins_over_the_file()
    {
        File.WriteAllText(_file, """{"from":"file"}""");

        Assert.Equal("""{"from":"env"}""", FirebaseSettings.ReadJson(Config("""{"from":"env"}""", _file)));
    }

    [Fact]
    public void Reads_the_key_under_its_env_prod_name()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [FirebaseSettings.EnvName] = """{"type":"service_account"}""" })
            .Build();

        Assert.Equal("""{"type":"service_account"}""", FirebaseSettings.ReadJson(config));
    }

    [Fact]
    public void Drops_single_quotes_an_env_file_reader_kept()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [FirebaseSettings.EnvName] = """ '{"type":"service_account"}' """ })
            .Build();

        Assert.Equal("""{"type":"service_account"}""", FirebaseSettings.ReadJson(config));
    }

    [Fact]
    public void Reads_the_file_named_by_its_env_prod_name()
    {
        File.WriteAllText(_file, """{"type":"service_account"}""");
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [FirebaseSettings.FileEnvName] = $"\"{_file}\"" })
            .Build();

        Assert.Equal("""{"type":"service_account"}""", FirebaseSettings.ReadJson(config));
    }

    [Fact]
    public void The_section_wins_over_the_env_prod_name()
    {
        IConfiguration config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Firebase:ServiceAccountJson"] = """{"from":"section"}""",
                [FirebaseSettings.EnvName] = """{"from":"env"}""",
            })
            .Build();

        Assert.Equal("""{"from":"section"}""", FirebaseSettings.ReadJson(config));
    }

    [Fact]
    public void An_empty_or_missing_file_means_no_key()
    {
        File.WriteAllText(_file, "\n");

        Assert.Null(FirebaseSettings.ReadJson(Config(path: _file)));
        Assert.Null(FirebaseSettings.ReadJson(Config(path: _file + ".missing")));
        Assert.Null(FirebaseSettings.ReadJson(Config()));
    }

    [Fact]
    public void Dev_null_means_no_key()
    {
        if (OperatingSystem.IsWindows()) return;

        Assert.Null(FirebaseSettings.ReadJson(Config(path: "/dev/null")));
    }
}
