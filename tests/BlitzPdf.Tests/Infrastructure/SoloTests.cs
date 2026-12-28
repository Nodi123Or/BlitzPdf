namespace BlitzPdf.Tests.Infrastructure;

/// <summary>
/// Tests that run one after another, with nothing beside them: those that measure time or allocations, look into caches
/// shared by the process or switch its settings, and those that keep many threads busy.
/// </summary>
[CollectionDefinition(nameof(SoloTests), DisableParallelization = true)]
public sealed class SoloTests;
