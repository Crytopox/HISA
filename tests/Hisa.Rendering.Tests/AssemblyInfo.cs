// Headless Avalonia shares the render loop across test classes.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
