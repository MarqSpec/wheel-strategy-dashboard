namespace MarqSpec.WheelStrategyDashboard.Api;

/// <summary>
/// The Postgres connection (ARCHITECTURE.md D-9), bound from the <c>Database</c> configuration section.
/// The value comes from the environment (<c>Database__ConnectionString</c>), never from a committed file.
/// </summary>
public sealed class DatabaseOptions
{
    public const string SectionName = "Database";

    public string ConnectionString { get; set; } = string.Empty;
}
