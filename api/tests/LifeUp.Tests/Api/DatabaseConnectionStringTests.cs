using Npgsql;

namespace LifeUp.Tests.Api;

public sealed class DatabaseConnectionStringTests
{
    [Fact]
    public void ApplyDefaultPoolSettings_AddsConservativeDefaultsWhenMissing()
    {
        const string input = "Host=db.example.com;Port=5432;Database=lifeup";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);

        Assert.Equal("db.example.com", builder.Host);
        Assert.Equal(5432, builder.Port);
        Assert.Equal("lifeup", builder.Database);
        Assert.True(builder.Pooling);
        Assert.Equal(5, builder.MaxPoolSize);
        Assert.Equal(30, builder.ConnectionIdleLifetime);
        Assert.Equal(10, builder.ConnectionPruningInterval);
    }

    [Theory]
    [InlineData("MaxPoolSize=12")]
    [InlineData("Maximum Pool Size=12")]
    [InlineData("maximum pool size=12")]
    [InlineData("maxpoolsize=12")]
    public void ApplyDefaultPoolSettings_PreservesExplicitMaxPoolSizeAliases(string option)
    {
        var input = $"Host=localhost;Database=lifeup;{option}";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);

        Assert.Equal(12, builder.MaxPoolSize);
        Assert.Equal(30, builder.ConnectionIdleLifetime);
        Assert.Equal(10, builder.ConnectionPruningInterval);
    }

    [Theory]
    [InlineData("Connection Idle Lifetime=120", 120)]
    [InlineData("ConnectionIdleLifetime=120", 120)]
    [InlineData("connection idle lifetime=0", 0)]
    public void ApplyDefaultPoolSettings_PreservesExplicitConnectionIdleLifetimeAliases(string option, int expected)
    {
        var input = $"Host=localhost;Database=lifeup;{option}";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);

        Assert.Equal(5, builder.MaxPoolSize);
        Assert.Equal(expected, builder.ConnectionIdleLifetime);
        Assert.Equal(10, builder.ConnectionPruningInterval);
    }

    [Theory]
    [InlineData("Connection Pruning Interval=20", 20)]
    [InlineData("ConnectionPruningInterval=20", 20)]
    [InlineData("connection pruning interval=0", 0)]
    public void ApplyDefaultPoolSettings_PreservesExplicitConnectionPruningIntervalAliases(string option, int expected)
    {
        var input = $"Host=localhost;Database=lifeup;{option}";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);

        Assert.Equal(5, builder.MaxPoolSize);
        Assert.Equal(30, builder.ConnectionIdleLifetime);
        Assert.Equal(expected, builder.ConnectionPruningInterval);
    }

    [Fact]
    public void ApplyDefaultPoolSettings_PreservesExplicitValuesMatchingNpgsqlDefaults()
    {
        const string input = "Host=localhost;Database=lifeup;Maximum Pool Size=100;Connection Idle Lifetime=300;Connection Pruning Interval=10";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);

        Assert.Equal(input, result);
        Assert.Equal(100, builder.MaxPoolSize);
        Assert.Equal(300, builder.ConnectionIdleLifetime);
        Assert.Equal(10, builder.ConnectionPruningInterval);
    }

    [Fact]
    public void ApplyDefaultPoolSettings_LeavesConnectionStringUnchangedWhenPoolingDisabled()
    {
        const string input = "Host=localhost;Database=lifeup;Pooling=false";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);

        Assert.Equal(input, result);
        Assert.False(builder.Pooling);
        Assert.False(builder.ShouldSerialize("Maximum Pool Size"));
        Assert.False(builder.ShouldSerialize("Connection Idle Lifetime"));
        Assert.False(builder.ShouldSerialize("Connection Pruning Interval"));
    }

    [Fact]
    public void ApplyDefaultPoolSettings_PreservesAllExplicitKeysWithAliases()
    {
        const string input = "Host=localhost;Database=lifeup;MaxPoolSize=12;Connection Idle Lifetime=120;Connection Pruning Interval=20";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);

        Assert.Equal(input, result);
        Assert.Equal(12, builder.MaxPoolSize);
        Assert.Equal(120, builder.ConnectionIdleLifetime);
        Assert.Equal(20, builder.ConnectionPruningInterval);
    }

    [Fact]
    public void ApplyDefaultPoolSettings_RaisesDefaultMaxPoolSizeToMatchExplicitMinPoolSize()
    {
        const string input = "Host=localhost;Database=lifeup;Minimum Pool Size=6";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);
        using var dataSource = NpgsqlDataSource.Create(result);

        Assert.NotNull(dataSource);
        Assert.Equal(6, builder.MinPoolSize);
        Assert.Equal(6, builder.MaxPoolSize);
        Assert.Equal(30, builder.ConnectionIdleLifetime);
        Assert.Equal(10, builder.ConnectionPruningInterval);
    }

    [Fact]
    public void ApplyDefaultPoolSettings_RaisesDefaultConnectionIdleLifetimeToMatchExplicitPruningInterval()
    {
        const string input = "Host=localhost;Database=lifeup;Connection Pruning Interval=60";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);
        using var dataSource = NpgsqlDataSource.Create(result);

        Assert.NotNull(dataSource);
        Assert.Equal(5, builder.MaxPoolSize);
        Assert.Equal(60, builder.ConnectionIdleLifetime);
        Assert.Equal(60, builder.ConnectionPruningInterval);
    }

    [Fact]
    public void ApplyDefaultPoolSettings_CapsDefaultPruningIntervalToExplicitShortIdleLifetime()
    {
        const string input = "Host=localhost;Database=lifeup;Connection Idle Lifetime=5";

        var result = Program.ApplyDefaultPoolSettings(input);
        var builder = new NpgsqlConnectionStringBuilder(result);
        using var dataSource = NpgsqlDataSource.Create(result);

        Assert.NotNull(dataSource);
        Assert.Equal(5, builder.MaxPoolSize);
        Assert.Equal(5, builder.ConnectionIdleLifetime);
        Assert.Equal(5, builder.ConnectionPruningInterval);
    }

    [Theory]
    [InlineData("Host=db.example.com;Port=5432;Database=lifeup")]
    [InlineData("Host=localhost;Database=lifeup;Minimum Pool Size=6")]
    [InlineData("Host=localhost;Database=lifeup;MinPoolSize=6")]
    [InlineData("Host=localhost;Database=lifeup;Connection Pruning Interval=60")]
    [InlineData("Host=localhost;Database=lifeup;Connection Idle Lifetime=5")]
    [InlineData("Host=localhost;Database=lifeup;Connection Idle Lifetime=120")]
    [InlineData("Host=localhost;Database=lifeup;Minimum Pool Size=6;Connection Pruning Interval=60")]
    [InlineData("Host=localhost;Database=lifeup;Pooling=false")]
    public void ApplyDefaultPoolSettings_ProducesValidNpgsqlDataSource(string input)
    {
        var result = Program.ApplyDefaultPoolSettings(input);

        using var dataSource = NpgsqlDataSource.Create(result);

        Assert.NotNull(dataSource);
    }
}
