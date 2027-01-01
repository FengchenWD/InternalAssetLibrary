namespace InternalAssetLibrary.Server.Services;

// Startup-only maintenance policy; deliberately separate from persisted business settings.
internal sealed class MigrationProtection
{
    internal const string ConfigurationKey = "Maintenance:MigrationSafeMode";
    public bool Enabled { get; }
    public bool BusinessTasksEnabled { get; }
    public DateTimeOffset? CleanupNotBeforeUtc { get; }

    public MigrationProtection(IConfiguration configuration)
    {
        var value = configuration[ConfigurationKey];
        if (value is not null && !bool.TryParse(value, out _))
            throw new InvalidOperationException("Maintenance:MigrationSafeMode must be explicitly true or false; restart after changing it.");
        Enabled = value is not null && bool.Parse(value);
        var resume = configuration["Maintenance:ResumeBusinessTasks"];
        if (resume is not null && !bool.TryParse(resume, out _))
            throw new InvalidOperationException("Maintenance:ResumeBusinessTasks must be explicitly true or false.");
        BusinessTasksEnabled = !Enabled || resume is not null && bool.Parse(resume);
        if (Enabled && BusinessTasksEnabled)
        {
            if (!DateTimeOffset.TryParse(configuration["Maintenance:CleanupNotBeforeUtc"],
                    System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var boundary) || boundary.Offset != TimeSpan.Zero)
                throw new InvalidOperationException("Resumed business cleanup in SafeMode requires the approved UTC CleanupNotBeforeUtc boundary.");
            CleanupNotBeforeUtc = boundary;
        }
    }

    // Resuming jobs must not immediately consume the migration's overdue backlog.
    // Explicit owner-authorized recycle/permanent-delete remains a normal API path.
    public bool AllowsAutomaticCleanup(DateTimeOffset? dueAt) => BusinessTasksEnabled && dueAt is not null &&
        (CleanupNotBeforeUtc is null || dueAt >= CleanupNotBeforeUtc);

    public object Status => new
    {
        migrationSafeMode = Enabled,
        automaticCleanupPaused = !BusinessTasksEnabled,
        derivativeRecoveryPaused = !BusinessTasksEnabled,
        legacyCleanupDeferredBeforeUtc = CleanupNotBeforeUtc,
        localBackupRetentionPaused = Enabled,
        backupCreationPaused = false,
        businessWritesBlocked = false,
        databaseInitializationMayWrite = true,
        restartRequiredToChange = true,
        cosLifecycleRulesControlled = false
    };

    public void LogStatus(ILogger logger) => logger.LogInformation(
        "Maintenance safe mode = {Enabled}; business background tasks = {BusinessTasks}; cleanup boundary = {Boundary}. Backup pruning remains paused in SafeMode. Explicit business writes and backup creation remain enabled; COS lifecycle rules are external.",
        Enabled, BusinessTasksEnabled, CleanupNotBeforeUtc);
}
