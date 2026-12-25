using Xunit;

namespace ZR.Tests
{
    [CollectionDefinition("WfTests")]
    public sealed class WfTestCollection : ICollectionFixture<WfTestDb>
    {
    }
}
