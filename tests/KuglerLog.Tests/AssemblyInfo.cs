using Xunit.Sdk;
using Xunit.v3;

// The tests share one WPF application with one UI thread and the settings file
[assembly: Parallelization(Mode = ParallelMode.None)]
