namespace LocalMediaManager.Bridge;

/// <summary>
/// Single source of truth for task lifecycle statuses, batch-controllable queue task types,
/// and queue wakeup dispatching across task services and command endpoints.
/// </summary>
internal static class TaskLifecycleCatalog
{
    public const string TerminalStatusesSql =
        "('Completed','CompletedWithErrors','CompletedWithWarnings','NoResult','Blocked','Failed','Cancelled')";

    public const string BasicTerminalStatusesSql =
        "('Completed','Failed','Cancelled')";

    public const string ActiveStatusesSql =
        "('Pending','Preparing','FetchingMetadata','DownloadingImages','WritingMetadata','WritingNfo','Retrying','Running','Paused')";

    public const string RunningStatusesSql =
        "('Preparing','Running')";

    public const string QueuedStatusesSql =
        "('Pending','Retrying')";

    public const string InFlightStatusesSql =
        "('Pending','Preparing','Running','Retrying')";

    public const string InFlightOrPausedStatusesSql =
        "('Pending','Running','Retrying','Paused')";

    public const string BatchControllableTypesSql =
        "('Scan','Sync','Screenshot','GIF','Organizer','DeleteMetadata','DeleteMedia','OrphanResourceScan','DeleteResources','ImageCacheRebuild','ActorProfileComplete','Poster','Preview')";

    public static bool IsTerminal(string? status) => status is
        "Completed" or "CompletedWithErrors" or "CompletedWithWarnings" or "NoResult" or "Blocked" or "Failed" or "Cancelled";

    public static bool IsActive(string? status) => status is
        "Pending" or "Preparing" or "FetchingMetadata" or "DownloadingImages" or "WritingMetadata" or "WritingNfo" or "Retrying" or "Running" or "Paused";

    public static void SignalWakeups(ISet<string> taskTypes)
    {
        if (taskTypes.Count == 0) return;
        if (taskTypes.Contains("Sync")) TaskQueueWakeup.Signal(TaskQueueWakeup.MetadataSync);
        if (taskTypes.Contains("Scan")) TaskQueueWakeup.Signal(TaskQueueWakeup.LibraryScan);
        if (taskTypes.Contains("ActorProfileComplete")) TaskQueueWakeup.Signal(TaskQueueWakeup.ActorProfile);
        if (taskTypes.Contains("ImageCacheRebuild")) TaskQueueWakeup.Signal(TaskQueueWakeup.ImageCache);
        if (taskTypes.Overlaps(["Poster", "Preview", "Screenshot", "GIF"])) TaskQueueWakeup.Signal(TaskQueueWakeup.ImageGeneration);
        if (taskTypes.Overlaps(["DeleteMetadata", "DeleteMedia", "OrphanResourceScan", "DeleteResources"])) TaskQueueWakeup.Signal(TaskQueueWakeup.SafeDelete);
        if (taskTypes.Contains("Organizer")) TaskQueueWakeup.Signal(TaskQueueWakeup.FileOrganizer);
    }
}
