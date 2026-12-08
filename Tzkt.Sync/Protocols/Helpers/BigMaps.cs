using System.Buffers.Binary;
using System.Numerics;
using System.Text.Json;
using Netezos.Contracts;
using Netezos.Encoding;
using Tzkt.Data.Models;

namespace Tzkt.Sync.Protocols
{
    /// <summary>
    /// One token whose owner changed in a paged owner ledger, owners given as protocol address indices.
    /// Null means the slot holds no owner: never filled, or burned.
    /// </summary>
    readonly record struct OwnerSlotChange(BigInteger TokenId, uint? PrevOwner, uint? Owner);

    static class BigMaps
    {
        public const int OwnerPageSize = 1024;
        const int OwnerSlotSize = 6;
        const int OwnerIndexSize = 4;

        /// <summary>
        /// Compares two versions of one page of a paged owner ledger (big_map nat bytes) slot by slot.
        /// Page p holds the slots of token ids p*1024 to p*1024+1023. Each 6-byte slot is the owner's 4-byte
        /// big-endian address index, 0x00000000 meaning no owner, then a 2-byte jurisdiction number, which is
        /// not a holder, so a slot whose number alone changed yields nothing.
        /// A missing page, a removed one, or slots past a page's end hold no owner.
        /// </summary>
        public static List<OwnerSlotChange> ParseOwnerPage(byte[] rawKey, byte[]? prevRawValue, byte[]? rawValue)
        {
            var firstTokenId = (Micheline.FromBytes(rawKey) as MichelineInt)!.Value * OwnerPageSize;
            var prev = prevRawValue == null ? [] : (Micheline.FromBytes(prevRawValue) as MichelineBytes)!.Value;
            var next = rawValue == null ? [] : (Micheline.FromBytes(rawValue) as MichelineBytes)!.Value;

            var slots = Math.Max(prev.Length, next.Length) / OwnerSlotSize;
            var res = new List<OwnerSlotChange>();
            for (int i = 0; i < slots; i++)
            {
                var prevOwner = ReadOwnerSlot(prev, i);
                var owner = ReadOwnerSlot(next, i);
                if (prevOwner != owner)
                    res.Add(new(firstTokenId + i, prevOwner, owner));
            }
            return res;
        }

        static uint? ReadOwnerSlot(byte[] page, int slot)
        {
            var start = slot * OwnerSlotSize;
            if (start + OwnerSlotSize > page.Length)
                return null;

            var owner = BinaryPrimitives.ReadUInt32BigEndian(page.AsSpan(start, OwnerIndexSize));
            return owner == 0 ? null : owner;
        }

        /// <summary>
        /// The address an owner slot names. An index no account holds stops Sync at the block, since listing
        /// the token without that holder would record a mint, transfer or burn the chain never made.
        /// </summary>
        public static string OwnerAddress(BigInteger tokenId, uint index, Func<int, Account?> heldByIndex)
        {
            if (index <= int.MaxValue && heldByIndex((int)index) is Account account)
                return account.Address;

            throw new Exception($"Owner page slot of token {tokenId} names address index {index}, which no account holds");
        }

        public static BigMapTag GetTags(Contract contract, TreeView bigmap, PagedLedgers pagedLedgers)
        {
            var schema = (bigmap.Schema as BigMapSchema)!;
            var tags = BigMapTag.None;

            if (IsPersistent(bigmap))
            {
                tags |= BigMapTag.Persistent;
                if (schema.Field == "metadata")
                {
                    if (schema.Key is StringSchema &&
                        schema.Value is BytesSchema)
                        tags |= BigMapTag.Metadata;
                }
                else if (contract.Kind == ContractKind.Asset && schema.Field == "token_metadata")
                {
                    if (schema.Key is NatSchema &&
                        schema.Value is PairSchema pair &&
                            pair.Left is NatSchema &&
                            pair.Right is MapSchema map &&
                                map.Key is StringSchema &&
                                map.Value is BytesSchema)
                        tags |= BigMapTag.TokenMetadata;
                }
            }

            if (contract.Kind == ContractKind.Asset && schema.Field == "ledger")
            {
                tags |= GetLedgerType(schema);
            }
            else if (IsOwnerPages(contract, schema, pagedLedgers))
            {
                tags |= BigMapTag.Ledger13;
            }

            return tags;
        }

        // A configured ledger whose %pages has another type would have none of its tokens indexed,
        // so Sync stops at the block rather than carry on without them.
        static bool IsOwnerPages(Contract contract, BigMapSchema schema, PagedLedgers pagedLedgers)
        {
            if (schema.Field != "pages" || !pagedLedgers.IsRegistry(contract.Address))
                return false;

            if (schema.Key is not NatSchema || schema.Value is not BytesSchema)
                throw new Exception($"Paged ledger {contract.Address} has a big_map %pages that is not nat bytes, so its tokens cannot be indexed");

            return true;
        }

        public static BigMapTag GetLedgerType(BigMapSchema schema)
        {
            switch ((schema.Key, schema.Value))
            {
                case (AddressSchema, NatSchema):
                    return BigMapTag.Ledger1;

                case (NatSchema, AddressSchema):
                    return BigMapTag.Ledger2;

                case (PairSchema p1, NatSchema):
                    if (p1.Left is AddressSchema && p1.Right is NatSchema)
                        return BigMapTag.Ledger3;
                    if (p1.Left is NatSchema && p1.Right is AddressSchema)
                        return BigMapTag.Ledger4;
                    break;

                case (AddressSchema, PairSchema p2):
                    if (p2.Left is NatSchema &&
                        p2.Right is MapSchema mapR &&
                        mapR.Key is AddressSchema &&
                        mapR.Value is NatSchema)
                        return BigMapTag.Ledger5;
                    if (p2.Left is MapSchema mapL &&
                        mapL.Key is AddressSchema &&
                        mapL.Value is NatSchema &&
                        p2.Right is NatSchema)
                        return BigMapTag.Ledger6;
                    if (p2.Children().Any(x => x is NatSchema && x.Name == "balance"))
                        return BigMapTag.Ledger8;
                    break;

                case (PairSchema p3, PairSchema p4):
                    if (p3.Left is AddressSchema && p3.Right is NatSchema &&
                        p4.Children().Any(x => x is NatSchema && x.Name == "balance"))
                        return BigMapTag.Ledger9;
                    if (p3.Left is NatSchema && p3.Right is AddressSchema &&
                        p4.Children().Any(x => x is NatSchema && x.Name == "balance"))
                        return BigMapTag.Ledger10;
                    break;

                default:
                    break;
            }
            return BigMapTag.None;
        }

        public static List<(string Address, BigInteger TokeId, BigInteger Balance)> ParseLedger(BigMap bigmap, BigMapKey key, BigMapUpdate update)
        {
            switch (bigmap.Tags & BigMapTag.LedgerMask)
            {
                case BigMapTag.Ledger1:
                    return
                    [
                        (
                            key.JsonKey[1..37],
                            BigInteger.Zero,
                            update.Action != BigMapAction.RemoveKey
                                ? (Micheline.FromBytes(update.RawValue!) as MichelineInt)!.Value
                                : BigInteger.Zero
                        )
                    ];
                case BigMapTag.Ledger2:
                    return
                    [
                        (
                            update.JsonValue![1..37],
                            (Micheline.FromBytes(key.RawKey) as MichelineInt)!.Value,
                            update.Action != BigMapAction.RemoveKey
                                ? BigInteger.One
                                : BigInteger.Zero
                        )
                    ];
                case BigMapTag.Ledger3:
                    var pair = (Micheline.FromBytes(key.RawKey) as MichelinePrim)!;
                    return
                    [
                        (
                            pair.Args![0].ParseAddress(),
                            (pair.Args[1] as MichelineInt)!.Value,
                            update.Action != BigMapAction.RemoveKey
                                ? (Micheline.FromBytes(update.RawValue!) as MichelineInt)!.Value
                                : BigInteger.Zero
                        )
                    ];
                case BigMapTag.Ledger4:
                    pair = (Micheline.FromBytes(key.RawKey) as MichelinePrim)!;
                    return
                    [
                        (
                            pair.Args![1].ParseAddress(),
                            (pair.Args[0] as MichelineInt)!.Value,
                            update.Action != BigMapAction.RemoveKey
                                ? (Micheline.FromBytes(update.RawValue!) as MichelineInt)!.Value
                                : BigInteger.Zero
                        )
                    ];
                case BigMapTag.Ledger5:
                    pair = (Micheline.FromBytes(update.RawValue!) as MichelinePrim)!;
                    return
                    [
                        (
                            key.JsonKey[1..37],
                            BigInteger.Zero,
                            update.Action != BigMapAction.RemoveKey
                                ? (pair.Args![0] as MichelineInt)!.Value
                                : BigInteger.Zero
                        )
                    ];
                case BigMapTag.Ledger6:
                    pair = (Micheline.FromBytes(update.RawValue!) as MichelinePrim)!;
                    return
                    [
                        (
                            key.JsonKey[1..37],
                            BigInteger.Zero,
                            update.Action != BigMapAction.RemoveKey
                                ? (pair.Args![1] as MichelineInt)!.Value
                                : BigInteger.Zero
                        )
                    ];
                case BigMapTag.Ledger7: // custom handler for tzBTC
                    var micheKey = Micheline.Unpack((Micheline.FromBytes(key.RawKey) as MichelineBytes)!.Value);
                    if (micheKey is MichelinePrim keyPrim && keyPrim.Args?.Count == 2 &&
                        keyPrim.Args[0] is MichelineString keyType && keyType.Value == "ledger" &&
                        keyPrim.Args[1].TryParseAddress(out var address))
                    {
                        var micheValue = Micheline.Unpack((Micheline.FromBytes(update.RawValue!) as MichelineBytes)!.Value);
                        if (micheValue is MichelinePrim valuePrim && valuePrim.Args?.Count == 2 &&
                            valuePrim.Args[0] is MichelineInt balance)
                        {
                            return
                            [
                                (
                                    address,
                                    BigInteger.Zero,
                                    update.Action != BigMapAction.RemoveKey
                                        ? balance.Value
                                        : BigInteger.Zero
                                )
                            ];
                        }
                    }
                    return [];
                case BigMapTag.Ledger8:
                    using (var doc = JsonDocument.Parse(update.JsonValue!))
                    {
                        return
                        [
                            (
                                key.JsonKey[1..37],
                                BigInteger.Zero,
                                update.Action != BigMapAction.RemoveKey
                                    ? BigInteger.Parse(doc.RootElement.RequiredString("balance"))
                                    : BigInteger.Zero
                            )
                        ];
                    }
                case BigMapTag.Ledger9:
                    pair = (Micheline.FromBytes(key.RawKey) as MichelinePrim)!;
                    using (var doc = JsonDocument.Parse(update.JsonValue!))
                    {
                        return
                        [
                            (
                                pair.Args![0].ParseAddress(),
                                (pair.Args[1] as MichelineInt)!.Value,
                                update.Action != BigMapAction.RemoveKey
                                    ? BigInteger.Parse(doc.RootElement.RequiredString("balance"))
                                    : BigInteger.Zero
                            )
                        ];
                    }
                case BigMapTag.Ledger10:
                    pair = (Micheline.FromBytes(key.RawKey) as MichelinePrim)!;
                    using (var doc = JsonDocument.Parse(update.JsonValue!))
                    {
                        return
                        [
                            (
                                pair.Args![1].ParseAddress(),
                                (pair.Args[0] as MichelineInt)!.Value,
                                update.Action != BigMapAction.RemoveKey
                                    ? BigInteger.Parse(doc.RootElement.RequiredString("balance"))
                                    : BigInteger.Zero
                            )
                        ];
                    }
                case BigMapTag.Ledger11:
                    pair = (Micheline.FromBytes(update.RawValue!) as MichelinePrim)!;
                    var balances = (pair.Args![0] as MichelineArray)!;
                    var res = new List<(string, BigInteger, BigInteger)>(balances.Count);
                    foreach (var balance in balances)
                    {
                        var elt = (balance as MichelinePrim)!;
                        res.Add((
                            key.JsonKey[1..37],
                            (elt.Args![0] as MichelineInt)!.Value,
                            update.Action != BigMapAction.RemoveKey
                                ? (elt.Args[1] as MichelineInt)!.Value
                                : BigInteger.Zero
                        ));
                    }
                    return res;
                case BigMapTag.Ledger12:
                    pair = ((Micheline.FromBytes(update.RawValue!) as MichelinePrim)!.Args![1] as MichelinePrim)!;
                    var option = (pair.Args![1] as MichelinePrim)!;
                    if (option.Prim == PrimType.Some)
                    {
                        return
                        [
                            (
                                (pair.Args[0] as MichelinePrim)!.Args![1].ParseAddress(),
                                (option.Args![0] as MichelineInt)!.Value,
                                update.Action != BigMapAction.RemoveKey
                                    ? BigInteger.One
                                    : BigInteger.Zero
                            )
                        ];
                    }
                    return [];
                default:
                    throw new NotSupportedException("Unsupported ledger type");
            }
        }

        static bool IsPersistent(TreeView node)
        {
            while (node.Parent?.Schema is PairSchema)
                node = node.Parent;
            return node.Parent == null;
        }
    }
}
