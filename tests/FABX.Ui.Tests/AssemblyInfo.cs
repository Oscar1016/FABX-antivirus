using Xunit;

// Window and GDI tests count process-wide handles: no test runs next to another.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
