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
        public Dictionary<Guid, DateTimeOffset> FirstTold { get; } = [];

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

        public MemoryMapSource Source() => new(Entities, [], Relations, Evidence, Memories, Participants, FirstTold);
        public MemoryMapResponse Build(string configuredOwner = "") => MemoryMapService.Build(Source(), Now, configuredOwner);
    }

    [Theory]
    [InlineData(MemoryMode.Actual, true)]
    [InlineData(MemoryMode.Intended, false)]
    public void A_planned_bond_claim_makes_no_bond_group(MemoryMode mode, bool grouped)
    {
        var data = new Data();
        var owner = data.Entity("Dono Vinculo");
        owner.MarkOwner(Now);
        for (var i = 0; i < 4; i++)
        {
            var friend = data.Entity($"Colega {i}");
            var claim = new MemoryRecord($"Colega {i} é amigo do dono.", null, null, Now.AddMinutes(-i),
                new MemoryClaimAttributes(mode, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
            data.Memories.Add(claim);
            data.Participate(claim, owner, "dono");
            data.Participate(claim, friend, "amigo");
        }

        Assert.Equal(grouped, data.Build().Groups.Any(g => g.Kind == "bond"));
    }

    [Fact]
    public void Owner_is_the_marked_entity_and_the_name_is_only_a_fallback()
    {
        var data = new Data();
        var ana = data.Entity("Ana Souza");
        ana.MarkOwner(Now);
        var hub = data.Entity("Tomas");
        var support = data.Memory("Ana é amiga de Tomas.");
        data.Link(ana, "FRIEND_OF", hub, support);

        var map = data.Build();

        Assert.True(map.Nodes.Single(n => n.Id == ana.Id).IsOwner);
        Assert.False(map.Nodes.Single(n => n.Id == hub.Id).IsOwner);
    }

    [Fact]
    public void Configured_name_is_the_owner_only_when_exactly_one_entity_has_it()
    {
        var data = new Data();
        var hub = data.Entity("Tomas");
        var other = data.Entity("Lia Matos");
        var support = data.Memory("Tomas conhece Lia Matos.");
        data.Link(hub, "KNOWS", other, support);

        var unset = data.Build();
        Assert.False(unset.HasOwner);
        Assert.DoesNotContain(unset.Nodes, n => n.IsOwner);

        var named = data.Build("Tomas");
        Assert.True(named.HasOwner);
        Assert.True(named.Nodes.Single(n => n.Id == hub.Id).IsOwner);

        data.Entity("tomas");
        var ambiguous = data.Build("Tomas");
        Assert.False(ambiguous.HasOwner);
    }

    [Fact]
    public void Missing_target_keeps_the_entity_and_a_cycle_is_won_by_its_smallest_id()
    {
        var data = new Data();
        var owner = data.Entity("Dono Teste");
        owner.MarkOwner(Now);
        var kept = data.Entity("Caio Ramos");
        kept.MergeInto(Guid.NewGuid(), Now);
        var first = data.Entity("Dora Vale");
        var second = data.Entity("Dani Vale");
        first.MergeInto(second.Id, Now);
        second.MergeInto(first.Id, Now);
        var support = data.Memory("Caio conhece Dora Vale.");
        data.Participate(support, kept, "amigo");
        data.Participate(support, first, "amiga");
        data.Link(kept, "KNOWS", first, support);
        data.Link(first, "SAME_AS", second, support);

        var map = data.Build();

        var winner = first.Id.CompareTo(second.Id) < 0 ? first : second;
        var loser = winner == first ? second : first;
        Assert.Contains(map.Nodes, n => n.Id == kept.Id);
        Assert.Contains(map.Nodes, n => n.Id == winner.Id);
        Assert.DoesNotContain(map.Nodes, n => n.Id == loser.Id);
        Assert.DoesNotContain(map.Links, l => l.From == l.To);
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

    // Groups read every claim, so a group whose claims are all cut by the fact cap still exists; its facts are cut, not its group.
    [Fact]
    public void Groups_are_computed_before_the_fact_cap_and_the_entity_is_still_a_node()
    {
        var data = new Data();
        var owner = data.Entity("Dono Teste");
        owner.MarkOwner(Now);
        var person = data.Entity("Helena Rocha");
        for (var i = 0; i < 30; i++)
        {
            var memory = data.Memory($"Helena e o dono se encontraram {i}.", Now.AddDays(-i - 40));
            data.Participate(memory, owner, "dono");
            data.Participate(memory, person, "visita");
        }
        // Newer than the 30 above: with the cap of facts they are the ones cut.
        for (var i = 0; i < MemoryMapService.MaxFacts; i++)
            data.Participate(data.Memory($"Registro novo {i}.", Now.AddMinutes(-i)), owner, "dono");

        var map = data.Build();

        Assert.True(map.Truncated);
        Assert.Contains(map.Groups, g => g.Key == $"e:{person.Id:D}" && g.Members.Contains(person.Id));
        var node = map.Nodes.Single(n => n.Id == person.Id);
        Assert.Equal($"e:{person.Id:D}", node.Group);
        Assert.Empty(node.Facts);
    }

    // Ended facts keep their time text and precision, and are marked as past; a fact still true is not.
    [Fact]
    public void Ended_fact_keeps_its_time_text_precision_and_the_ended_flag()
    {
        var data = new Data();
        var ana = data.Entity("Ana Souza");
        var ended = new MemoryRecord("Ana morou em Recife.", null, Now.AddDays(-30), Now.AddDays(-400),
            new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, "em 2019", MemoryTimePrecision.Approximate));
        var current = new MemoryRecord("Ana mora em Lisboa.", Now.AddDays(-30), null, Now.AddDays(-30),
            new MemoryClaimAttributes(MemoryMode.Actual, MemoryCertainty.Firm, MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        data.Memories.Add(ended);
        data.Memories.Add(current);
        data.Participate(ended, ana, "pessoa");
        data.Participate(current, ana, "pessoa");

        var facts = data.Build().Nodes.Single(n => n.Id == ana.Id).Facts.ToDictionary(f => f.Id);

        var past = facts[ended.Id];
        Assert.True(past.Ended);
        Assert.Equal("em 2019", past.TimeText);
        Assert.Equal(MemoryTimePrecision.Approximate.ToString(), past.TimePrecision);
        Assert.False(facts[current.Id].Ended);
        Assert.Null(facts[current.Id].TimeText);
    }

    // Set 13: everything recorded on one day (the import), evidence over two years. The groups come from the evidence days.
    [Fact]
    public void A_history_imported_in_one_day_forms_groups_from_the_days_of_its_evidence()
    {
        var withEvidence = ImportedHistory(true);
        var withoutEvidence = ImportedHistory(false);

        Assert.Contains(withEvidence.Groups, g => g.Kind == "entity");
        Assert.DoesNotContain(withoutEvidence.Groups, g => g.Kind == "entity");
    }

    private static MemoryMapResponse ImportedHistory(bool evidenceDays)
    {
        var data = new Data();
        var owner = data.Entity("Dono Teste");
        owner.MarkOwner(Now);
        var person = data.Entity("Helena Rocha");
        for (var i = 0; i < 30; i++)
        {
            var memory = data.Memory($"Helena e o dono se encontraram {i}.", Now.AddHours(-1));
            data.Participate(memory, owner, "dono");
            data.Participate(memory, person, "visita");
            if (evidenceDays) data.FirstTold[memory.Id] = Now.AddDays(-20 * i - 5);
        }
        return data.Build();
    }

    [Fact]
    public void Facts_carry_the_first_day_they_were_told_beside_the_last()
    {
        var data = new Data();
        var ana = data.Entity("Ana Souza");
        var memory = data.Memory("Ana gosta de café.", Now.AddDays(-1));
        data.Participate(memory, ana, "pessoa");
        data.FirstTold[memory.Id] = Now.AddDays(-700);

        var fact = data.Build().Nodes.Single(n => n.Id == ana.Id).Facts.Single();

        Assert.Equal(Now.AddDays(-700), fact.FirstToldAt);
        Assert.Equal(Now.AddDays(-1), fact.CreatedAt);
    }

    // The real totals survive the cut: nodes are all sent, facts and links are cut, and the entity detail loads what was cut.
    [Fact]
    public void Totals_are_real_when_facts_and_links_are_cut_and_the_detail_loads_the_rest()
    {
        var data = new Data();
        var owner = data.Entity("Dono Teste");
        owner.MarkOwner(Now);
        var star = data.Entity("Helena Rocha");
        var others = Enumerable.Range(0, MemoryMapService.MaxLinks + 100).Select(i => data.Entity($"Pessoa {i:D4}")).ToArray();
        // 5,200 claims: the 200 oldest are cut from the facts shown. The star is in the 2,500 oldest, so its facts are cut.
        for (var i = 0; i < MemoryMapService.MaxFacts + 200; i++)
        {
            var memory = data.Memory($"Registro {i}.", Now.AddMinutes(-i));
            data.Participate(memory, owner, "dono");
            data.Participate(memory, others[i % others.Length], "tema");
            if (i >= 2700) data.Participate(memory, star, "visita");
        }

        var map = data.Build();

        Assert.True(map.Truncated);
        Assert.Equal(MemoryMapService.MaxFacts + 200, map.TotalFacts);
        Assert.Equal(others.Length + 1, map.TotalLinks);
        Assert.Equal(MemoryMapService.MaxLinks, map.Links.Count);
        Assert.Equal(others.Length + 2, map.Nodes.Count);
        var node = map.Nodes.Single(n => n.Id == star.Id);
        Assert.Equal(2500, node.FactCount);
        Assert.Equal(2300, node.Facts.Count);
        Assert.Equal(1, node.LinkCount);
        var first = map.Nodes.Single(n => n.Id == others[0].Id);
        Assert.Equal(2, first.FactCount);
        Assert.Equal(2, first.Facts.Count);

        var detail = MemoryMapService.BuildDetail(data.Source(), Now, others[^1].Id)!;
        Assert.Single(detail.Facts);
        Assert.Contains(detail.Links, l => l.From == owner.Id || l.To == owner.Id);
        var starDetail = MemoryMapService.BuildDetail(data.Source(), Now, star.Id)!;
        Assert.Equal(MemoryMapService.MaxDetail, starDetail.Facts.Count);
        Assert.True(starDetail.Truncated);
        Assert.Null(MemoryMapService.BuildDetail(data.Source(), Now, Guid.NewGuid()));
    }

    // A claim with more than twelve people besides the owner draws no line; it stays a fact of each of them.
    [Theory]
    [InlineData(12, 12)]
    [InlineData(13, 0)]
    public void A_claim_with_many_participants_draws_lines_only_up_to_the_bound(int people, int lines)
    {
        var data = new Data();
        var owner = data.Entity("Dono Teste");
        owner.MarkOwner(Now);
        var crowd = Enumerable.Range(0, people).Select(i => data.Entity($"Convidado {i:D2}")).ToArray();
        var memory = data.Memory("Todos foram à festa.");
        data.Participate(memory, owner, "dono");
        foreach (var guest in crowd) data.Participate(memory, guest, "convidado");

        var map = data.Build();

        Assert.Equal(lines, map.Links.Count);
        Assert.All(crowd, g => Assert.Equal(1, map.Nodes.Single(n => n.Id == g.Id).FactCount));
        Assert.All(crowd, g => Assert.Single(map.Nodes.Single(n => n.Id == g.Id).Facts));
    }

    // Set 12: many ended relations. They leave the bond group, but the people, the links (marked past) and the facts all stay reachable.
    [Fact]
    public void Ended_relations_leave_the_bond_group_and_keep_the_people_the_links_and_the_facts()
    {
        var data = new Data();
        var owner = data.Entity("Dono Teste");
        owner.MarkOwner(Now);
        var relatives = Enumerable.Range(0, 9).Select(i => data.Entity($"Parente {i}")).ToArray();
        for (var i = 0; i < relatives.Length; i++)
        {
            var support = data.Memory($"Parente {i} é da família do dono.");
            var relation = new MemoryRelation(owner.Id, "PARENT_OF", relatives[i].Id, null, i < 6 ? Now.AddDays(-10) : null, Now);
            data.Relations.Add(relation);
            data.Evidence.Add(new(relation.Id, support.Id, Now));
            data.Participate(support, relatives[i], "pessoa");
        }

        var map = data.Build();

        // Six ended, three current: fewer than four people, so no bond group; nothing else is lost.
        Assert.DoesNotContain(map.Groups, g => g.Kind == "bond");
        Assert.Equal(10, map.Nodes.Count);
        Assert.Equal(9, map.Links.Count);
        Assert.Equal(6, map.Links.Count(l => l.Ended));
        Assert.All(relatives, r => Assert.Single(map.Nodes.Single(n => n.Id == r.Id).Facts));

        // The same people with eight current bonds make the group, and ending two of them takes exactly those two out.
        var eight = new Data();
        var boss = eight.Entity("Dono Teste");
        boss.MarkOwner(Now);
        var kin = Enumerable.Range(0, 8).Select(i => eight.Entity($"Parente {i}")).ToArray();
        for (var i = 0; i < kin.Length; i++)
        {
            var support = eight.Memory($"Parente {i} é da família do dono.");
            var relation = new MemoryRelation(boss.Id, "PARENT_OF", kin[i].Id, null, i < 2 ? Now.AddDays(-10) : null, Now);
            eight.Relations.Add(relation);
            eight.Evidence.Add(new(relation.Id, support.Id, Now));
        }
        var group = Assert.Single(eight.Build().Groups, g => g.Key == "b:family");
        Assert.Equal(kin.Skip(2).Select(k => k.Id).Order(), group.Members.Order());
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
        Assert.True(map.Nodes.Count <= entityCount + 1);
        Assert.True(sw.ElapsedMilliseconds < 60_000);
    }
}
