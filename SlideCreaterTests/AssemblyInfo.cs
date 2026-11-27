using Microsoft.VisualStudio.TestTools.UnitTesting;

// The suite is pure-function (no shared fixtures) but runs sequentially, house style — the
// explicit attribute also satisfies MSTEST0001.
[assembly: DoNotParallelize]
