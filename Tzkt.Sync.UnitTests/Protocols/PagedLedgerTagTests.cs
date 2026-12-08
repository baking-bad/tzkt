using Netezos.Contracts;
using Netezos.Encoding;
using Tzkt.Data.Models;
using Tzkt.Sync.Protocols;

namespace Tzkt.Sync.UnitTests.Protocols
{
    public class PagedLedgerTagTests
    {
        const string Registry = "KT1BEqzn5Wx8uJrZNvuS9DVHmLvG9td3fDLi";
        const string Other = "KT1PWx2mnDueood7fEmfbBDKx1D9BAnnXitn";

        static TreeView BigMapNode(string field, string keyType, string valueType)
        {
            var type = Micheline.FromJson($$"""
                {"prim":"pair","args":[
                    {"prim":"big_map","args":[{"prim":"{{keyType}}"},{"prim":"{{valueType}}"}],"annots":["%{{field}}"]},
                    {"prim":"nat","annots":["%next_token_id"]}
                ]}
                """)!;
            var value = Micheline.FromJson("""{"prim":"Pair","args":[{"int":"5"},{"int":"0"}]}""")!;
            return Schema.Create((MichelinePrim)type).ToTreeView(value).Nodes()
                .First(x => x.Schema.Prim == PrimType.big_map);
        }

        static BigMapTag Tags(string address, TreeView node) => BigMaps.GetTags(
            new Contract
            {
                Id = 1,
                Address = address,
                Type = AccountType.Contract,
                Kind = ContractKind.SmartContract,
                FirstLevel = 1,
                LastLevel = 1
            },
            node,
            PagedLedgers.Parse([new() { Registry = Registry }]));

        [Fact]
        public void ConfiguredRegistryPagesIsNftLedger()
        {
            var tags = Tags(Registry, BigMapNode("pages", "nat", "bytes"));

            Assert.Equal(BigMapTag.Ledger13, tags & BigMapTag.LedgerMask);
            Assert.NotEqual(BigMapTag.None, tags & BigMapTag.LedgerNft);
        }

        [Fact]
        public void UnconfiguredContractPagesIsNotLedger()
        {
            var tags = Tags(Other, BigMapNode("pages", "nat", "bytes"));

            Assert.Equal(BigMapTag.None, tags & BigMapTag.LedgerMask);
        }

        [Fact]
        public void ConfiguredRegistryOtherBigMapIsNotLedger()
        {
            var tags = Tags(Registry, BigMapNode("metadata_pages", "nat", "bytes"));

            Assert.Equal(BigMapTag.None, tags & BigMapTag.LedgerMask);
        }

        [Theory]
        [InlineData("nat", "nat")]
        [InlineData("string", "bytes")]
        public void ConfiguredRegistryPagesOfOtherTypeStopsSync(string keyType, string valueType)
        {
            var ex = Assert.Throws<Exception>(() => Tags(Registry, BigMapNode("pages", keyType, valueType)));

            Assert.Contains(Registry, ex.Message);
        }
    }
}
