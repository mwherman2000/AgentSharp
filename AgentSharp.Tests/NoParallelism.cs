// The tests share process-wide state that a test class cannot isolate by itself: PersonaRegistry.Current (some tests replace it),
// and the working directory, where automatic saves write their transcripts. Running the classes one at a time (the suite
// takes about five seconds) is what stops one class's registry swap or transcript cleanup landing in the middle of another's test.
[assembly: Xunit.CollectionBehavior(DisableTestParallelization = true)]
