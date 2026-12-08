using System.Runtime.CompilerServices;
using Netezos.Contracts;
using Netezos.Encoding;
using Tzkt.Sync.Services;

namespace Tzkt.Sync.Protocols
{
    /// <summary>
    /// The configured paged owner ledgers, each with the contract its tokens are listed under:
    /// the registry itself, or a separate contract whose storage names the registry at data.registry.
    /// </summary>
    public sealed class PagedLedgers
    {
        static readonly byte[] KT1 = [2, 90, 121];

        readonly Dictionary<string, string> ListingByRegistry;
        readonly HashSet<string> SeparateListings;

        PagedLedgers(Dictionary<string, string> listingByRegistry)
        {
            ListingByRegistry = listingByRegistry;
            SeparateListings = listingByRegistry
                .Where(x => x.Key != x.Value)
                .Select(x => x.Value)
                .ToHashSet();
        }

        /// <summary>
        /// Refuses an entry whose addresses are not KT1 addresses, a registry named twice,
        /// and any contract that would hold the tokens of two registries.
        /// </summary>
        public static PagedLedgers Parse(IEnumerable<PagedLedgerConfig> entries)
        {
            var listingByRegistry = new Dictionary<string, string>();
            var registryByListing = new Dictionary<string, string>();
            foreach (var entry in entries)
            {
                RequireContractAddress(entry.Registry, "a paged ledger");
                if (entry.ListUnder != null)
                    RequireContractAddress(entry.ListUnder, $"the contract to list {entry.Registry} under");

                var listing = entry.ListUnder ?? entry.Registry;
                if (!listingByRegistry.TryAdd(entry.Registry, listing))
                    throw new InvalidOperationException($"Protocols:PagedLedgers names {entry.Registry} twice");

                if (!registryByListing.TryAdd(listing, entry.Registry))
                    throw new InvalidOperationException(
                        $"Protocols:PagedLedgers lists both {registryByListing[listing]} and {entry.Registry} under {listing}");
            }

            foreach (var (registry, listing) in listingByRegistry)
            {
                if (listing != registry && listingByRegistry.ContainsKey(listing))
                    throw new InvalidOperationException(
                        $"Protocols:PagedLedgers lists {registry} under {listing}, which is itself a paged ledger");
            }

            return new(listingByRegistry);
        }

        static void RequireContractAddress(string address, string role)
        {
            if (address.Length != 36 || !address.StartsWith("KT1") || !Base58.TryParse(address, KT1, out _))
                throw new InvalidOperationException($"Protocols:PagedLedgers gives '{address}' as {role}, which is not a KT1 address");
        }

        public bool IsRegistry(string address) => ListingByRegistry.ContainsKey(address);

        /// <summary>
        /// A contract no entry names lists its own tokens.
        /// </summary>
        public string ListUnder(string registry) => ListingByRegistry.GetValueOrDefault(registry, registry);

        /// <summary>
        /// Whether the contract lists another contract's paged ledger, so its ledger tags come from that ledger.
        /// </summary>
        public bool IsSeparateListing(string address) => SeparateListings.Contains(address);

        // Remembered by the value's byte array rather than by row Id, which a reorg reuses once it reverts the row,
        // or by row object, whose value a protocol migration may replace; every new value is a new array.
        static readonly ConditionalWeakTable<byte[], string> MatchedRegistry = [];

        /// <summary>
        /// Whether a listing contract's storage row names the registry at data.registry,
        /// decoding each stored value only until it is found to name it.
        /// </summary>
        public static bool NamesRegistry(Data.Models.Storage storage, Schema schema, string registry)
        {
            var value = storage.RawValue;
            if (MatchedRegistry.TryGetValue(value, out var matched) && matched == registry)
                return true;

            if (ReadRegistry(schema.ToTreeView(Micheline.FromBytes(value))) != registry)
                return false;

            MatchedRegistry.AddOrUpdate(value, registry);
            return true;
        }

        /// <summary>
        /// The address a listing contract's storage holds at data.registry, or null where it holds none.
        /// </summary>
        public static string? ReadRegistry(TreeView storage)
        {
            var node = storage.Nodes().FirstOrDefault(x => x.Path == "data.registry");
            return node?.Schema is AddressSchema && node.Value.TryParseAddress(out var address) ? address : null;
        }
    }
}
