using Xunit;

// A console FABX watches the whole machine: two at once take each other's ETW sessions and freeze each other's
// programs, and one freezes the programs another test starts meanwhile. This project's tests run one at a time.
[assembly: CollectionBehavior(DisableTestParallelization = true)]
