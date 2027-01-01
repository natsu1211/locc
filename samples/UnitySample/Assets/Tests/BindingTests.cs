using NUnit.Framework;
using Locc.Uni.Samples;

namespace Locc.Uni.Tests
{
    public class BindingTests
    {
        [Test]
        public void Bind_BothControls_KeepPlayerMarkupLiteralAndRefreshOnSwitch()
        {
            SampleProbe.Run();
        }
    }
}
