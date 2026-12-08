namespace Tzkt.Sync.Services
{
    public class TezosProtocolsConfig
    {
        public bool Validation { get; set; } = true;
        public List<string>? Precompiles { get; set; } = null;

        /// <summary>
        /// Contracts whose big_map %pages (nat bytes) is a paged owner ledger, indexed as NFTs.
        /// </summary>
        public List<PagedLedgerConfig> PagedLedgers { get; set; } = [];
    }

    public class PagedLedgerConfig
    {
        public string Registry { get; set; } = "";

        /// <summary>
        /// The contract the registry's tokens are listed under, when not the registry itself.
        /// Its storage must name the registry at data.registry.
        /// </summary>
        public string? ListUnder { get; set; }
    }

    public static class TezosProtocolsConfigExt
    {
        public static TezosProtocolsConfig GetTezosProtocolsConfig(this IConfiguration config)
        {
            return config.GetSection("Protocols")?.Get<TezosProtocolsConfig>() ?? new();
        }
    }
}
