using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NUnit.Framework;

namespace Selected {

  public sealed class Many {

    private static IEnumerable<int> Cases() => Enumerable.Range(0, 2001);

    [TestCaseSource(nameof(Cases))]
    public void Runs(int index) => Assert.That(index, Is.GreaterThanOrEqualTo(0));

  }

}

namespace Beside {

  public sealed class Outside {

    [Test]
    public void LeavesAFile() {
      var marker = Environment.GetEnvironmentVariable("SELECT_LIMIT_MARKER");
      if (marker is not null)
        File.WriteAllText(marker, "ran");
    }

  }

}
