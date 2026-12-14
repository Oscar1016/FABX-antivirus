using Xunit;

// The MSI tests read big files and the process tests start programs: nothing runs next to anything else.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
