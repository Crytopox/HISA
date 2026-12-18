// Headless Avalonia shares dispatcher-bound resources across test classes.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
