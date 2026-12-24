// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Diagnostics;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Xunit;
namespace Aegis.Application.Tests;
// Service fixes of the map (owner by mark, merged entities, dated facts) and the node-to-group contract. Invented data only.
public sealed class MemoryMapServiceFixesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private sealed class Data
    {
        public List<MemoryEntity> Entities { get; } = [];
        public List<MemoryRecord> Memories { get; } = [];
        public List<MemoryRelation> Relations { get; } = [];
        public List<MemoryRelationEvidence> Evidence { get; } = [];
        public List<MemoryParticipant> Participants { get; } = [];

        public MemoryEntity Entity(string name, string kind = "person")
        {
            var entity = new MemoryEntity(name, kind, Now.AddDays(-Entities.Count - 40));
            Entities.Add(entity);
            return entity;
        }

        public MemoryRecord Memory(string text, DateTimeOffset? at = null)
        {
            var memory = new MemoryRecord(text, null, null, at ?? Now.AddMinutes(-Memories.Count - 1));
            Memories.Add(memory);
            return memory;
        }

        public void Participate(MemoryRecord claim, MemoryEntity entity, string role) =>
            Participants.Add(new(claim.Id, entity.Id, role, null, null, null, MemoryParticipantLink.Resolved, Now));

        public void Link(MemoryEntity from, string predicate, MemoryEntity to, MemoryRecord support)
        {
            var relation = new MemoryRelation(from.Id, predicate, to.Id, null, null, Now);
            Relations.Add(relation);
            Evidence.Add(new(relation.Id, support.Id, Now));
        }

        public MemoryMapSource Source() => new(Entities, [], Relations, Evidence, Memories, Participants);
        public MemoryMapResponse Build() => MemoryMapService.Build(Source(), Now);
    }

    [Fact]
    public void Owner_is_the_marked_entity_and_the_name_is_only_a_fallback()
    {
        var data = new Data();
        var ana = data.Entity("Ana Souza");
        ana.MarkOwner(Now);
        var hub = data.Entity("Pedro");
        var support = data.Memory("Ana é amiga de Pedro.");
        data.Link(ana, "FRIEND_OF", hub, support);

        var map = data.Build();

        Assert.True(map.Nodes.Single(n => n.Id == ana.Id).IsOwner);
        Assert.False(map.Nodes.Single(n => n.Id == hub.Id).IsOwner);
    }

    [Fact]
    public void Name_is_the_owner_only_when_nothing_is_marked()
    {
        var data = new Data();
        var hub = data.Entity("Pedro");
        var other = data.Entity("Lia Matos");
        var support = data.Memory("Pedro conhece Lia Matos.");
        data.Link(hub, "KNOWS", other, support);

        var map = data.Build();

        Assert.True(map.Nodes.Single(n => n.Id == hub.Id).IsOwner);
    }

    [Fact]
    public void Merged_entity_is_folded_into_the_end_of_its_chain()
    {
        var data = new Data();
        var owner = data.Entity("Dono Teste");
        owner.MarkOwner(Now);
        var old = data.Entity("Bia Lima");
        var target = data.Entity("Beatriz Lima");
        old.MergeInto(target.Id, Now);
        var clinic = data.Entity("Clínica Central", "place");
        var support = data.Memory("Bia trabalha na Clínica Central.");
        data.Participate(support, old, "funcionária");
        data.Participate(support, clinic, "local");
        data.Link(old, "WORKS_AT", clinic, support);

        var map = data.Build();

        Assert.DoesNotContain(map.Nodes, n => n.Id == old.Id);
        var node = map.Nodes.Single(n => n.Id == target.Id);
        Assert.Contains("Bia Lima", node.Aliases);
        Assert.Contains(support.Id, node.Facts.Select(f => f.Id));
        var link = Assert.Single(map.Links);
        Assert.Equal(target.Id, link.From);
        Assert.Equal(clinic.Id, link.To);
    }

    [Fact]
    public void Facts_are_dated_by_the_day_they_were_told_not_by_the_database_write()
    {
        var data = new Data();
        var ana = data.Entity("Ana Souza");
        var old = data.Memory("Ana gosta de café.", Now.AddDays(-40));
        old.ConfirmedByOwner(Now.AddDays(-2));
        data.Participate(old, ana, "pessoa");

        var map = data.Build();

        var fact = map.Nodes.Single(n => n.Id == ana.Id).Facts.Single();
        Assert.Equal(Now.AddDays(-2), fact.CreatedAt);
        Assert.Equal(Now.AddDays(-2), old.LastConfirmedAt);
    }

    [Fact]
    public void Each_node_carries_the_key_of_its_primary_group_and_is_listed_in_that_group()
    {
        var data = new Data();
        var owner = data.Entity("Dono Teste");
        owner.MarkOwner(Now);
        var person = data.Entity("Helena Rocha");
        for (var i = 0; i < 30; i++)
        {
            var memory = data.Memory($"Helena e o dono se encontraram {i}.", Now.AddDays(-i - 1));
            data.Participate(memory, owner, "dono");
            data.Participate(memory, person, "visita");
        }

        var map = data.Build();

        var key = $"e:{person.Id:D}";
        var node = map.Nodes.Single(n => n.Id == person.Id);
        Assert.Equal(key, node.Group);
        Assert.Null(map.Nodes.Single(n => n.Id == owner.Id).Group);
        var group = map.Groups.Single(g => g.Key == key);
        Assert.Equal("entity", group.Kind);
        Assert.Equal(person.Id, group.EntityId);
        Assert.Equal("Helena Rocha", group.Label);
        Assert.Contains(person.Id, group.Members);
        Assert.Equal(group.Members.Distinct().Count(), group.Members.Count);
    }

    // Scale of the whole map endpoint (service with its caps), synthetic and invented. The numbers are printed.
    [Theory]
    [InlineData(1_000, 300)]
    [InlineData(10_000, 3_000)]
    [InlineData(30_000, 3_000)]
    public void Scale_of_the_map_service_is_measured(int claimCount, int entityCount)
    {
        var random = new Random(23);
        var data = new Data();
        var owner = data.Entity("Dono Escala");
        owner.MarkOwner(Now);
        var people = Enumerable.Range(0, entityCount).Select(i => data.Entity($"Entidade {i:D4}", i % 3 == 0 ? "person" : "thing")).ToArray();
        for (var i = 0; i < claimCount; i++)
        {
            var memory = data.Memory($"Registro sintético {i} sobre a entidade.", Now.AddMinutes(-i * 7));
            data.Participate(memory, owner, "dono");
            data.Participate(memory, people[random.Next(people.Length)], "tema");
            if (i % 2 == 0) data.Participate(memory, people[random.Next(people.Length)], "outro");
        }
        var sw = Stopwatch.StartNew();
        var map = data.Build();
        sw.Stop();
        var json = JsonSerializer.Serialize(map, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        ScaleReport.Line($"[MEMGROUPS-SCALE] service claims={claimCount} entities={entityCount} ms={sw.ElapsedMilliseconds} nodes={map.Nodes.Count} links={map.Links.Count} groups={map.Groups.Count} truncated={map.Truncated} jsonBytes={json.Length}");
        Assert.True(map.Nodes.Count <= MemoryMapService.MaxNodes);
    }
}
