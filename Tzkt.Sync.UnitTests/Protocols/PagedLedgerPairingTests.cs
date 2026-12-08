using Netezos.Contracts;
using Netezos.Encoding;
using Tzkt.Sync.Protocols;
using Tzkt.Sync.Services;

namespace Tzkt.Sync.UnitTests.Protocols
{
    public class PagedLedgerPairingTests
    {
        const string Registry = "KT1BEqzn5Wx8uJrZNvuS9DVHmLvG9td3fDLi";
        const string RegistryBytes = "011d23c1d3d2f8a4ea5e8784b8f7ecf2ad304c0fe600";
        const string Router = "KT1PWx2mnDueood7fEmfbBDKx1D9BAnnXitn";
        const string Other = "KT18oDJJKXMKhfE1bSuAPGp92pYcwVDiqsPw";

        static PagedLedgerConfig Entry(string registry, string? listUnder = null) => new() { Registry = registry, ListUnder = listUnder };

        static PagedLedgers Parse(params PagedLedgerConfig[] entries) => PagedLedgers.Parse(entries);

        [Fact]
        public void EntryWithoutListUnderListsUnderItsRegistry()
        {
            var ledgers = Parse(Entry(Registry));

            Assert.True(ledgers.IsRegistry(Registry));
            Assert.Equal(Registry, ledgers.ListUnder(Registry));
            Assert.False(ledgers.IsSeparateListing(Registry));
        }

        [Fact]
        public void EntryWithListUnderListsUnderThatContract()
        {
            var ledgers = Parse(Entry(Registry, Router));

            Assert.True(ledgers.IsRegistry(Registry));
            Assert.False(ledgers.IsRegistry(Router));
            Assert.Equal(Router, ledgers.ListUnder(Registry));
            Assert.True(ledgers.IsSeparateListing(Router));
            Assert.False(ledgers.IsSeparateListing(Registry));
        }

        [Fact]
        public void UnconfiguredContractIsNeitherRegistryNorListing()
        {
            var ledgers = Parse(Entry(Registry, Router));

            Assert.False(ledgers.IsRegistry(Other));
            Assert.False(ledgers.IsSeparateListing(Other));
        }

        [Fact]
        public void RegistryNamedTwiceIsRefused()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Parse(
                Entry(Registry),
                Entry(Registry, Router)));

            Assert.Contains(Registry, ex.Message);
        }

        [Fact]
        public void TwoRegistriesUnderOneContractAreRefused()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Parse(
                Entry(Registry, Other),
                Entry(Router, Other)));

            Assert.Contains(Other, ex.Message);
        }

        [Fact]
        public void RegistryListedUnderAnotherRegistryIsRefused()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Parse(
                Entry(Registry, Router),
                Entry(Router)));

            Assert.Contains(Router, ex.Message);
        }

        [Fact]
        public void RegistryListedUnderARegistryListedElsewhereIsRefused()
        {
            var ex = Assert.Throws<InvalidOperationException>(() => Parse(
                Entry(Registry, Router),
                Entry(Router, Other)));

            Assert.Contains(Router, ex.Message);
        }

        [Theory]
        [InlineData("")]
        [InlineData("tz1burnburnburnburnburnburnburjAYjjX")]
        [InlineData("KT1BEqzn5Wx8uJrZNvuS9DVHmLvG9td3fDLj")]
        [InlineData("not an address")]
        public void RegistryThatIsNotAContractAddressIsRefused(string registry)
        {
            Assert.Throws<InvalidOperationException>(() => Parse(Entry(registry)));
        }

        [Theory]
        [InlineData("")]
        [InlineData("tz1burnburnburnburnburnburnburjAYjjX")]
        [InlineData("KT1PWx2mnDueood7fEmfbBDKx1D9BAnnXito")]
        public void ListUnderThatIsNotAContractAddressIsRefused(string listUnder)
        {
            Assert.Throws<InvalidOperationException>(() => Parse(Entry(Registry, listUnder)));
        }

        // A router-shaped storage: the registry address sits in the record %data beside a big_map.
        static Schema RouterSchema(string registryType) => Schema.Create((MichelinePrim)Micheline.FromJson($$"""
            {"prim":"pair","args":[
                {"prim":"bool","annots":["%active"]},
                {"prim":"pair","args":[
                    {"prim":"pair","args":[
                        {"prim":"big_map","args":[{"prim":"bytes"},{"prim":"bytes"}],"annots":["%extension"]},
                        {"prim":"{{registryType}}","annots":["%registry"]}
                    ],"annots":["%data"]},
                    {"prim":"option","args":[{"prim":"address"}],"annots":["%pending_admin"]}
                ]}
            ]}
            """)!);

        static IMicheline RouterValue(string registryValue) => Micheline.FromJson($$"""
            {"prim":"Pair","args":[
                {"prim":"True"},
                {"prim":"Pair","args":[{"prim":"Pair","args":[{"int":"7"},{{registryValue}}]},{"prim":"None"}]}
            ]}
            """)!;

        static TreeView Storage(string registryType, string registryValue)
            => RouterSchema(registryType).ToTreeView(RouterValue(registryValue));

        // A router's storage row as Sync holds it, naming the given registry.
        static Data.Models.Storage Row(int id, string registry) => new()
        {
            Id = id,
            Level = 1,
            ContractId = 2,
            RawValue = RouterValue($$"""{"string":"{{registry}}"}""").ToBytes(),
            JsonValue = "{}"
        };

        [Fact]
        public void RowNamingTheRegistryMatches()
        {
            Assert.True(PagedLedgers.NamesRegistry(Row(5, Registry), RouterSchema("address"), Registry));
        }

        [Fact]
        public void RowNamingAnotherRegistryDoesNotMatch()
        {
            Assert.False(PagedLedgers.NamesRegistry(Row(5, Other), RouterSchema("address"), Registry));
        }

        [Fact]
        public void RowReusingAMatchedIdIsReadAgain()
        {
            var schema = RouterSchema("address");
            Assert.True(PagedLedgers.NamesRegistry(Row(6, Registry), schema, Registry));

            Assert.False(PagedLedgers.NamesRegistry(Row(6, Other), schema, Registry));
        }

        [Fact]
        public void RowWhoseValueIsReplacedIsReadAgain()
        {
            var schema = RouterSchema("address");
            var row = Row(8, Registry);
            Assert.True(PagedLedgers.NamesRegistry(row, schema, Registry));

            row.RawValue = Row(8, Other).RawValue;

            Assert.False(PagedLedgers.NamesRegistry(row, schema, Registry));
        }

        [Fact]
        public void RowMatchedForOneRegistryDoesNotMatchAnother()
        {
            var schema = RouterSchema("address");
            var row = Row(7, Registry);
            Assert.True(PagedLedgers.NamesRegistry(row, schema, Registry));

            Assert.False(PagedLedgers.NamesRegistry(row, schema, Router));
        }

        [Fact]
        public void StoredRegistryReadFromString()
        {
            Assert.Equal(Registry, PagedLedgers.ReadRegistry(Storage("address", $$"""{"string":"{{Registry}}"}""")));
        }

        [Fact]
        public void StoredRegistryReadFromBytes()
        {
            Assert.Equal(Registry, PagedLedgers.ReadRegistry(Storage("address", $$"""{"bytes":"{{RegistryBytes}}"}""")));
        }

        [Fact]
        public void StorageWhoseRegistryIsNotAnAddressHasNone()
        {
            Assert.Null(PagedLedgers.ReadRegistry(Storage("bytes", $$"""{"bytes":"{{RegistryBytes}}"}""")));
        }

        [Fact]
        public void StorageWithoutDataRegistryHasNone()
        {
            var storage = Schema
                .Create((MichelinePrim)Micheline.FromJson("""
                    {"prim":"pair","args":[{"prim":"address","annots":["%registry"]},{"prim":"nat","annots":["%count"]}]}
                    """)!)
                .ToTreeView(Micheline.FromJson($$"""
                    {"prim":"Pair","args":[{"string":"{{Registry}}"},{"int":"0"}]}
                    """)!);

            Assert.Null(PagedLedgers.ReadRegistry(storage));
        }
    }
}
