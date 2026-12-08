using System.Buffers.Binary;
using System.Numerics;
using Netezos.Encoding;
using Tzkt.Data.Models;
using Tzkt.Sync.Protocols;

namespace Tzkt.Sync.UnitTests.Protocols
{
    public class PagedLedgerTests
    {
        const int PageId = 2;
        const int FirstTokenId = PageId * 1024;

        // Non-zero in both bytes, so a decoder that reads the stamp as part of an owner gets a wrong index.
        const ushort Stamp = 0x0102;

        static byte[] Key(BigInteger pageId) => new MichelineInt(pageId).ToBytes();

        // Each slot is 6 bytes: the owner's protocol address index, 4 bytes big-endian, 0 meaning no owner,
        // then the title's 2-byte jurisdiction number.
        static byte[] Slots(params (uint Owner, ushort Jurisdiction)[] slots)
        {
            var bytes = new byte[slots.Length * 6];
            for (int i = 0; i < slots.Length; i++)
            {
                BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(i * 6), slots[i].Owner);
                BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 6 + 4), slots[i].Jurisdiction);
            }
            return new MichelineBytes(bytes).ToBytes();
        }

        static byte[] Page(params uint[] owners)
            => Slots([.. owners.Select(owner => (owner, owner == 0 ? (ushort)0 : Stamp))]);

        static List<OwnerSlotChange> Parse(byte[]? prev, byte[]? next)
            => BigMaps.ParseOwnerPage(Key(PageId), prev, next);

        [Fact]
        public void MintIntoEmptySlot()
        {
            var changes = Parse(Page(7, 0), Page(7, 9));

            Assert.Equal([new OwnerSlotChange(FirstTokenId + 1, null, 9)], changes);
        }

        [Fact]
        public void MintIntoNewPage()
        {
            var changes = Parse(null, Page(5, 6));

            Assert.Equal(
            [
                new OwnerSlotChange(FirstTokenId, null, 5),
                new OwnerSlotChange(FirstTokenId + 1, null, 6),
            ], changes);
        }

        [Fact]
        public void MoveBetweenOwners()
        {
            var changes = Parse(Page(7, 8), Page(7, 3));

            Assert.Equal([new OwnerSlotChange(FirstTokenId + 1, 8, 3)], changes);
        }

        [Fact]
        public void BurnToNoOwnerSlot()
        {
            var changes = Parse(Page(7, 8), Page(0, 8));

            Assert.Equal([new OwnerSlotChange(FirstTokenId, 7, null)], changes);
        }

        [Fact]
        public void SeveralSlotsInOneUpdate()
        {
            var changes = Parse(Page(1, 2, 0, 4), Page(0, 6, 3, 4));

            Assert.Equal(
            [
                new OwnerSlotChange(FirstTokenId, 1, null),
                new OwnerSlotChange(FirstTokenId + 1, 2, 6),
                new OwnerSlotChange(FirstTokenId + 2, null, 3),
            ], changes);
        }

        [Fact]
        public void PageGrownByPadding()
        {
            var changes = Parse(Page(7, 8), Page(7, 8, 0, 0, 9));

            Assert.Equal([new OwnerSlotChange(FirstTokenId + 4, null, 9)], changes);
        }

        [Fact]
        public void RemovedPageBurnsEveryOwnedSlot()
        {
            var changes = Parse(Page(7, 0, 8), null);

            Assert.Equal(
            [
                new OwnerSlotChange(FirstTokenId, 7, null),
                new OwnerSlotChange(FirstTokenId + 2, 8, null),
            ], changes);
        }

        [Fact]
        public void UnchangedPageYieldsNothing()
        {
            Assert.Empty(Parse(Page(7, 8), Page(7, 8)));
        }

        [Fact]
        public void HighestIndexIsUnsigned()
        {
            var changes = Parse(Page(7, 0), Page(7, uint.MaxValue));

            Assert.Equal([new OwnerSlotChange(FirstTokenId + 1, null, uint.MaxValue)], changes);
        }

        [Fact]
        public void JurisdictionNumberOnlyChangeYieldsNothing()
        {
            var changes = Parse(Slots((7, 1), (8, 1)), Slots((7, 1), (8, 2)));

            Assert.Empty(changes);
        }

        [Fact]
        public void OwnerAndJurisdictionNumberChangedTogetherYieldOneMove()
        {
            var changes = Parse(Slots((7, 1), (8, 1)), Slots((7, 1), (3, 2)));

            Assert.Equal([new OwnerSlotChange(FirstTokenId + 1, 8, 3)], changes);
        }

        [Fact]
        public void StampBesideNoOwnerHoldsNoOwner()
        {
            var changes = Parse(Slots((0, 0), (0, 5)), Slots((0, 5), (9, 5)));

            Assert.Equal([new OwnerSlotChange(FirstTokenId + 1, null, 9)], changes);
        }

        const string Holder = "KT1BEqzn5Wx8uJrZNvuS9DVHmLvG9td3fDLi";

        static Account? HeldByIndex(int index) => index == 9 ? new Contract
        {
            Id = 1,
            Address = Holder,
            Type = AccountType.Contract,
            Kind = ContractKind.SmartContract,
            FirstLevel = 1,
            LastLevel = 1,
            Index = 9
        } : null;

        [Fact]
        public void OwnerIndexHeldByAnAccountNamesItsAddress()
        {
            Assert.Equal(Holder, BigMaps.OwnerAddress(FirstTokenId, 9, HeldByIndex));
        }

        [Fact]
        public void OwnerIndexNoAccountHoldsStopsSync()
        {
            var ex = Assert.Throws<Exception>(() => BigMaps.OwnerAddress(FirstTokenId, 8, HeldByIndex));

            Assert.Contains($"token {FirstTokenId}", ex.Message);
            Assert.Contains("index 8", ex.Message);
        }

        [Fact]
        public void OwnerIndexPastAnyAccountIndexStopsSync()
        {
            var ex = Assert.Throws<Exception>(() => BigMaps.OwnerAddress(FirstTokenId, uint.MaxValue, HeldByIndex));

            Assert.Contains($"index {uint.MaxValue}", ex.Message);
        }
    }
}
