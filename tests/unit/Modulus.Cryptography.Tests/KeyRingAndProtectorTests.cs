using System.Security.Cryptography;
using FluentAssertions;
using Microsoft.Extensions.Options;
using Modulus.Core.Abstractions.DataProtection;
using Xunit;

namespace Modulus.Cryptography.Tests;

[Trait("Category", "Unit")]
public sealed class KeyRingAndProtectorTests
{
    private static readonly PostQuantumKeyPair Recipient = PostQuantumKeys.GenerateRecipient();

    private static DataKeyRing Ring(IDataKeyRingStore? store = null, bool create = true, PostQuantumKeyPair? keys = null, TimeProvider? clock = null)
    {
        keys ??= Recipient;
        return new DataKeyRing(store ?? new InMemoryDataKeyRingStore(), keys.PublicKey, keys.PrivateKey, create, clock ?? TimeProvider.System);
    }

    private static PostQuantumPersonalDataProtector Protector(IDataKeyRing ring, string purpose = "Test", string? hashKey = null) =>
        new(ring, Options.Create(new PostQuantumCryptographyOptions { Purpose = purpose, SearchHashKey = hashKey }));

    [Fact]
    public void The_first_key_is_created_on_use_and_stored_sealed()
    {
        var store = new InMemoryDataKeyRingStore();
        var ring = Ring(store);

        var id = ring.CurrentKeyId;

        ring.KeyIds.Should().Equal(id);
        var stored = store.Load().Single();
        stored.KeyId.Should().Be(id);
        stored.Envelope.Should().NotBeEmpty();
        // The store holds an envelope, not the 32-byte key: it is larger than a key and opens only with the private key.
        stored.Envelope.Length.Should().BeGreaterThan(1000);
    }

    [Fact]
    public void An_empty_ring_is_not_filled_when_creating_is_off()
    {
        var ring = Ring(create: false);
        var act = () => ring.CurrentKeyId;
        act.Should().Throw<InvalidOperationException>().WithMessage("*empty*");
    }

    [Fact]
    public void Rotate_adds_a_current_key_and_keeps_the_old_ones()
    {
        var ring = Ring();
        var first = ring.CurrentKeyId;
        var second = ring.Rotate();

        second.Should().NotBe(first);
        ring.CurrentKeyId.Should().Be(second);
        ring.KeyIds.Should().Equal(first, second);
    }

    [Fact]
    public void A_ring_reads_back_through_the_store_with_the_private_key()
    {
        var store = new InMemoryDataKeyRingStore();
        var first = Ring(store);
        var ciphertext = Protector(first).Protect("secret value");
        first.Rotate();

        var restarted = Ring(store, create: false);
        restarted.KeyIds.Should().HaveCount(2);
        Protector(restarted).Unprotect(ciphertext).Should().Be("secret value");
    }

    [Fact]
    public void A_ring_cannot_be_read_with_another_private_key()
    {
        var store = new InMemoryDataKeyRingStore();
        _ = Ring(store).CurrentKeyId;

        var other = Ring(store, create: false, keys: PostQuantumKeys.GenerateRecipient());
        var act = () => other.KeyIds;
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void The_file_store_survives_a_restart_and_refuses_a_duplicate_id()
    {
        var path = Path.Combine(Path.GetTempPath(), "modulus-ring-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var ring = Ring(new FileDataKeyRingStore(path));
            var id = ring.CurrentKeyId;
            var ciphertext = Protector(ring).Protect("kept");

            File.ReadAllText(path).Should().NotContain("kept");
            var again = Ring(new FileDataKeyRingStore(path), create: false);
            again.CurrentKeyId.Should().Be(id);
            Protector(again).Unprotect(ciphertext).Should().Be("kept");

            var store = new FileDataKeyRingStore(path);
            var act = () => store.Add(store.Load().Single());
            act.Should().Throw<InvalidOperationException>();
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".lock");
        }
    }

    [Fact]
    public void Protect_round_trips_and_is_not_deterministic()
    {
        var protector = Protector(Ring());
        var a = protector.Protect("Ünïcode ✓ 123");
        var b = protector.Protect("Ünïcode ✓ 123");

        a.Should().StartWith("pq1.");
        a.Should().NotBe(b);
        a.Should().NotContain("123");
        protector.Unprotect(a).Should().Be("Ünïcode ✓ 123");
        protector.Unprotect(protector.Protect("")).Should().BeEmpty();
    }

    [Fact]
    public void Old_values_still_read_after_a_rotation()
    {
        var ring = Ring();
        var protector = Protector(ring);
        var old = protector.Protect("before");
        ring.Rotate();
        var recent = protector.Protect("after");

        old.Split('.')[1].Should().NotBe(recent.Split('.')[1]);
        protector.Unprotect(old).Should().Be("before");
        protector.Unprotect(recent).Should().Be("after");
    }

    [Fact]
    public void A_changed_or_foreign_value_is_refused()
    {
        var ring = Ring();
        var protector = Protector(ring);
        var value = protector.Protect("data");

        var flipped = value[..^2] + (value[^2] == 'A' ? 'B' : 'A') + value[^1];
        new[] { flipped, "pq1.nokey.AAAA", "pq1.", "plain text", "pq1.k1.!!!" }
            .Select(v => (Action)(() => protector.Unprotect(v)))
            .Should().AllSatisfy(act => act.Should().Throw<CryptographicException>());
    }

    [Fact]
    public void A_value_does_not_open_under_another_purpose()
    {
        var ring = Ring();
        var value = Protector(ring, "customers").Protect("data");

        var act = () => Protector(ring, "orders").Unprotect(value);
        act.Should().Throw<CryptographicException>();
    }

    [Fact]
    public void Hash_is_stable_keyed_and_needs_a_key()
    {
        var ring = Ring();
        var key = PostQuantumKeys.GenerateSecret();
        var protector = Protector(ring, hashKey: key);

        protector.Hash("a@b.c").Should().Be(protector.Hash("a@b.c"));
        protector.Hash("a@b.c").Should().NotBe(protector.Hash("x@b.c"));
        protector.Hash("a@b.c").Should().NotBe(Protector(ring, hashKey: PostQuantumKeys.GenerateSecret()).Hash("a@b.c"));

        var act = () => Protector(ring).Hash("a");
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void A_short_hash_key_is_refused()
    {
        var act = () => Protector(Ring(), hashKey: Convert.ToBase64String(new byte[8]));
        act.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Concurrent_use_shares_one_first_key()
    {
        var store = new InMemoryDataKeyRingStore();
        var ring = Ring(store);

        Parallel.For(0, 32, _ => ring.CurrentKeyId.Should().NotBeNull());

        store.Load().Should().HaveCount(1);
    }

    [Fact]
    public void Nodes_that_create_and_rotate_together_keep_every_key()
    {
        var path = Path.Combine(Path.GetTempPath(), "modulus-ring-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            // Each node has its own store and ring over one file, as separate processes would.
            var nodes = Enumerable.Range(0, 8).Select(_ => Ring(new FileDataKeyRingStore(path))).ToArray();
            var values = new System.Collections.Concurrent.ConcurrentBag<string>();
            var threads = nodes.Select((node, i) => new Thread(() =>
            {
                values.Add(Protector(node).Protect("kept"));
                node.Rotate();
                values.Add(Protector(node).Protect("kept"));
            })).ToList();
            threads.ForEach(t => t.Start());
            threads.ForEach(t => t.Join());

            var reader = Protector(Ring(new FileDataKeyRingStore(path), create: false));
            values.Should().HaveCount(16).And.AllSatisfy(v => reader.Unprotect(v).Should().Be("kept"));
        }
        finally
        {
            File.Delete(path);
            File.Delete(path + ".lock");
        }
    }
}
