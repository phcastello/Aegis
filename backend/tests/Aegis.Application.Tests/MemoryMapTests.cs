// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Xunit;
namespace Aegis.Application.Tests;
public sealed class MemoryMapTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    // Invented data only. Builds the raw source the store would return and runs the same builder.
    private sealed class Graph
    {
        public List<MemoryEntity> Entities { get; } = [];
        public List<MemoryEntityAlias> Aliases { get; } = [];
        public List<MemoryRelation> Relations { get; } = [];
        public List<MemoryRelationEvidence> Evidence { get; } = [];
        public List<MemoryRecord> Memories { get; } = [];

        public MemoryEntity Entity(string name, string? kind = null, bool retired = false)
        {
            var entity = new MemoryEntity(name, kind, Now.AddDays(-Entities.Count - 1));
            if (retired) entity.Retire(Now);
            Entities.Add(entity);
            return entity;
        }

        public MemoryRecord Memory(string text, DateTimeOffset? at = null)
        {
            var memory = new MemoryRecord(text, null, null, at ?? Now.AddMinutes(-Memories.Count - 1));
            Memories.Add(memory);
            return memory;
        }

        public MemoryRelation Link(MemoryEntity from, string predicate, MemoryEntity to, MemoryRecord support,
            DateTimeOffset? validUntil = null)
        {
            var relation = new MemoryRelation(from.Id, predicate, to.Id, null, validUntil, Now.AddMinutes(-Relations.Count - 1));
            Relations.Add(relation);
            Evidence.Add(new MemoryRelationEvidence(relation.Id, support.Id, Now));
            return relation;
        }

        public List<MemoryParticipant> Participants { get; } = [];

        public MemoryParticipant Participant(MemoryRecord claim, MemoryEntity? entity, string role,
            MemoryParticipantLink link = MemoryParticipantLink.Resolved)
        {
            var participant = new MemoryParticipant(claim.Id, entity?.Id, role, null, null, null, link, Now);
            Participants.Add(participant);
            return participant;
        }

        public MemoryMapSource Source() => new(Entities, Aliases, Relations, Evidence, Memories, Participants);
        public MemoryMapResponse Build() => MemoryMapService.Build(Source(), Now);
    }

    [Fact]
    public void Empty_graph_has_no_nodes_links_or_facts()
    {
        var map = new Graph().Build();

        Assert.Empty(map.Nodes);
        Assert.Empty(map.Links);
        Assert.Empty(map.Unlinked);
        Assert.False(map.Truncated);
        Assert.Equal(Now, map.GeneratedAt);
    }

    [Fact]
    public void Link_carries_its_fact_and_both_nodes_list_it()
    {
        var g = new Graph();
        var ana = g.Entity("Ana Souza", "person");
        var clinic = g.Entity("Clínica Central", "place");
        var fact = g.Memory("Ana trabalha na Clínica Central.");
        var link = g.Link(ana, "WORKS_AT", clinic, fact);

        var map = g.Build();

        var mapped = Assert.Single(map.Links);
        Assert.Equal(link.Id, mapped.Id);
        Assert.Equal("WORKS_AT", mapped.Label);
        Assert.Equal(new[] { fact.Id }, mapped.Facts);
        Assert.False(mapped.Ended);
        Assert.Equal(2, map.Nodes.Count);
        Assert.All(map.Nodes, node => Assert.Equal(new[] { fact.Id }, node.Facts.Select(f => f.Id)));
        Assert.Empty(map.Unlinked);
    }

    [Fact]
    public void Claim_with_one_resolved_participant_becomes_a_fact_and_a_node_without_a_link()
    {
        var g = new Graph();
        var ines = g.Entity("Inês Matos", "person");
        var town = g.Entity("Curitiba Sul", "place");
        var fact = g.Memory("Inês mora na zona sul da cidade.");
        g.Participant(fact, ines, "resident");
        g.Participant(fact, town, "place", MemoryParticipantLink.Probable);
        var map = g.Build();
        Assert.Empty(map.Links);
        var node = Assert.Single(map.Nodes);
        Assert.Equal(ines.Id, node.Id);
        Assert.Equal(new[] { fact.Id }, node.Facts.Select(f => f.Id));
        Assert.Empty(map.Unlinked);
    }

    [Fact]
    public void Claims_on_the_same_pair_give_one_link_labelled_by_the_other_role()
    {
        var g = new Graph();
        var otavio = g.Entity("Otávio Lins", "person");
        var marta = g.Entity("Marta Feijó", "person");
        var first = g.Memory("Otávio é colega de Marta Feijó.");
        var second = g.Memory("Marta Feijó fez a reunião com Otávio Lins.");
        g.Participant(first, otavio, "colega");
        g.Participant(first, marta, "colega");
        g.Participant(second, otavio, "reunião");
        g.Participant(second, marta, "anfitriã");
        var map = g.Build();
        var link = Assert.Single(map.Links);
        Assert.Equal("colega", link.Label); // the newest claim of the pair sets the label
        Assert.Equal(new[] { first.Id, second.Id }, link.Facts);
        Assert.Equal(2, map.Nodes.Count);
        Assert.Empty(map.Unlinked);
    }

    // Story: "I think she will become my partner" is a doubt, and a course that ended is over. Neither is a current tie.
    [Fact]
    public void A_doubt_draws_no_line_and_an_ended_claim_draws_an_ended_one()
    {
        var data = new Graph();
        var a = data.Entity("Noêmia", "person"); var b = data.Entity("Baltazar", "person"); var c = data.Entity("Oficina Azul", "place");
        var doubt = new MemoryRecord("Talvez Noêmia vire sócia de Baltazar", null, null, Now, new(MemoryMode.Actual, MemoryCertainty.Tentative,
            MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        var over = new MemoryRecord("Noêmia estudou na Oficina Azul", null, Now.AddDays(-3), Now, new(MemoryMode.Actual, MemoryCertainty.Firm,
            MemoryBasis.Stated, null, null, null, null, MemoryTimePrecision.Unknown));
        data.Memories.AddRange([doubt, over]);
        data.Participant(doubt, a, "sócia"); data.Participant(doubt, b, "sócio");
        data.Participant(over, a, "aluna"); data.Participant(over, c, "escola");

        var map = MemoryMapService.Build(data.Source(), Now);
        var link = Assert.Single(map.Links);
        Assert.True(link.Ended);
        Assert.Equal([over.Id], link.Facts);
        Assert.Contains(map.Nodes.Single(n => n.Id == b.Id).Facts, f => f.Id == doubt.Id);
    }

    [Fact]
    public void Owner_anchors_pairs_and_no_combination_is_added()
    {
        var g = new Graph();
        var owner = g.Entity(MemoryHybridRetriever.PersonalHubName, "person");
        var lia = g.Entity("Lia Prado", "person");
        var bruno = g.Entity("Bruno Teles", "person");
        var fact = g.Memory("Lia e Bruno Teles vieram ao jantar.");
        g.Participant(fact, lia, "convidada");
        g.Participant(fact, bruno, "convidado");
        g.Participant(fact, owner, "declarante");
        var map = g.Build();
        Assert.Equal(2, map.Links.Count);
        Assert.All(map.Links, link => Assert.Equal(owner.Id, link.From));
        Assert.Equal(new[] { "convidada", "convidado" }, map.Links.Select(l => l.Label).OrderBy(x => x));
        Assert.Equal(3, map.Nodes.Count);
        Assert.Empty(map.Unlinked);
    }

    [Fact]
    public void Existing_relation_blocks_a_new_pair_link_and_retired_or_probable_claims_stay_out()
    {
        var g = new Graph();
        var marta = g.Entity("Marta Feijó", "person");
        var otavio = g.Entity("Otávio Lins", "person");
        var retired = g.Entity("Nome Desativado", "person", retired: true);
        var support = g.Memory("Marta e Otávio trabalham juntos.");
        g.Link(marta, "WORKS_WITH", otavio, support);
        g.Participant(support, marta, "colega");
        g.Participant(support, otavio, "colega");
        var probable = g.Memory("Talvez Marta conheça alguém.");
        g.Participant(probable, marta, "conhecida", MemoryParticipantLink.Probable);
        g.Participant(probable, otavio, "conhecido", MemoryParticipantLink.Probable);
        var retiredClaim = g.Memory("Marta falou com a pessoa desativada.");
        g.Participant(retiredClaim, marta, "falante");
        g.Participant(retiredClaim, retired, "pessoa");
        var map = g.Build();
        var link = Assert.Single(map.Links);
        Assert.Equal("WORKS_WITH", link.Label);
        Assert.Equal(new[] { support.Id }, link.Facts);
        Assert.Contains(probable.Id, map.Unlinked.Select(f => f.Id));
        Assert.DoesNotContain(retired.Id, map.Nodes.Select(n => n.Id));
        // The claim with a retired co-participant keeps only the live participant as its node.
        var martaNode = Assert.Single(map.Nodes, n => n.Id == marta.Id);
        Assert.Contains(martaNode.Facts, f => f.Id == retiredClaim.Id);
        Assert.DoesNotContain(map.Unlinked, f => f.Id == retiredClaim.Id);
    }

    [Fact]
    public void Forgotten_and_superseded_content_never_leaves_the_server()
    {
        var g = new Graph();
        var ana = g.Entity("Ana Souza");
        var clinic = g.Entity("Clínica Central");
        var keep = g.Memory("Ana gosta de café.");
        var forgotten = g.Memory("SEGREDO_ESQUECIDO fala da Clínica Central.");
        forgotten.Forget(Now);
        var superseded = g.Memory("SEGREDO_SUBSTITUIDO sobre Ana Souza.");
        superseded.Supersede(keep.Id, Now);
        g.Link(ana, "LIKES", clinic, forgotten);
        g.Link(ana, "PREFERS", clinic, superseded);
        var retiredPerson = g.Entity("Pessoa Aposentada", retired: true);
        g.Memory("Pessoa Aposentada apareceu.");

        var map = g.Build();
        var json = JsonSerializer.Serialize(map);

        Assert.DoesNotContain("SEGREDO", json);
        Assert.DoesNotContain(forgotten.Id.ToString(), json);
        Assert.DoesNotContain(superseded.Id.ToString(), json);
        Assert.Empty(map.Links);
        Assert.Empty(map.Nodes);
        Assert.DoesNotContain(retiredPerson.Id, map.Nodes.Select(n => n.Id));
    }

    [Fact]
    public void Mentions_are_whole_words_accent_and_case_insensitive()
    {
        var g = new Graph();
        var jose = g.Entity("José Lima");
        var hit = g.Memory("ontem encontrei JOSE LIMA no mercado");
        var partial = g.Memory("o josé limahal fica longe");
        var inner = g.Memory("sobrenome José Limas é outro");

        var map = g.Build();

        var node = Assert.Single(map.Nodes);
        Assert.Equal(jose.Id, node.Id);
        Assert.Equal(new[] { hit.Id }, node.Mentions.Select(m => m.Id));
        Assert.Empty(node.Facts);
        Assert.Equal(new[] { partial.Id, inner.Id }, map.Unlinked.Select(f => f.Id));
    }

    [Fact]
    public void Shared_names_produce_no_mentions_for_any_holder()
    {
        var g = new Graph();
        g.Entity("Ana", "person");
        g.Entity("Ana", "pet");
        var alias = g.Entity("Clínica Sul");
        g.Aliases.Add(new MemoryEntityAlias(alias.Id, "Ana", Now));
        g.Memory("Ana chegou cedo");

        var map = g.Build();

        Assert.Empty(map.Nodes);
        Assert.Single(map.Unlinked);
    }

    [Fact]
    public void Alias_mentions_match_and_facts_are_not_repeated_as_mentions()
    {
        var g = new Graph();
        var person = g.Entity("Beatriz Alves");
        g.Aliases.Add(new MemoryEntityAlias(person.Id, "Bia", Now));
        var clinic = g.Entity("Clínica Central");
        var support = g.Memory("A Bia visita a Clínica Central");
        g.Link(person, "VISITS", clinic, support);
        var extra = g.Memory("Bia ligou de novo");

        var map = g.Build();

        var personNode = map.Nodes.Single(n => n.Id == person.Id);
        Assert.Equal(new[] { "Bia" }, personNode.Aliases);
        Assert.Equal(new[] { extra.Id }, personNode.Mentions.Select(m => m.Id));
        Assert.Equal(new[] { support.Id }, personNode.Facts.Select(f => f.Id));
        Assert.Empty(map.Unlinked);
    }

    [Fact]
    public void Mention_only_entity_is_a_node_without_a_link()
    {
        var g = new Graph();
        var pet = g.Entity("Thor", "pet");
        g.Memory("Thor dorme no sofá");

        var map = g.Build();

        var node = Assert.Single(map.Nodes);
        Assert.Equal(pet.Id, node.Id);
        Assert.Equal("PET", node.Kind);
        Assert.Single(node.Mentions);
        Assert.Empty(map.Links);
        Assert.Empty(map.Unlinked);
    }

    [Fact]
    public void Entity_without_fact_relation_or_mention_is_not_sent()
    {
        var g = new Graph();
        g.Entity("Nome Sem Uso");

        var map = g.Build();

        Assert.Empty(map.Nodes);
    }

    [Fact]
    public void Ended_link_is_marked_and_kept()
    {
        var g = new Graph();
        var a = g.Entity("Pessoa A");
        var b = g.Entity("Pessoa B");
        var support = g.Memory("A e B moraram juntos");
        g.Link(a, "LIVES_WITH", b, support, validUntil: Now.AddDays(-1));

        var mapped = Assert.Single(g.Build().Links);

        Assert.True(mapped.Ended);
        Assert.Equal(Now.AddDays(-1), mapped.ValidUntil);
    }

    [Fact]
    public void Unlinked_memories_are_listed_and_nothing_is_hidden()
    {
        var g = new Graph();
        var loose = Enumerable.Range(0, 3).Select(i => g.Memory($"Lembrança solta {i}")).ToArray();

        var map = g.Build();

        Assert.Equal(loose.Select(m => m.Id), map.Unlinked.Select(f => f.Id));
        Assert.False(map.Truncated);
    }

    [Fact]
    public void Node_cap_drops_links_and_marks_truncated()
    {
        var g = new Graph();
        var people = Enumerable.Range(0, MemoryMapService.MaxNodes + 1).Select(i => g.Entity($"Pessoa {i:D4}")).ToArray();
        for (var i = 0; i < people.Length - 1; i++)
            g.Link(people[i], "KNOWS", people[i + 1], g.Memory($"Pessoa {i:D4} conhece a Pessoa {i + 1:D4}"));

        var map = g.Build();

        Assert.True(map.Truncated);
        Assert.True(map.Nodes.Count <= MemoryMapService.MaxNodes);
        var nodeIds = map.Nodes.Select(n => n.Id).ToHashSet();
        Assert.All(map.Links, l => { Assert.Contains(l.From, nodeIds); Assert.Contains(l.To, nodeIds); });
    }

    [Fact]
    public void Link_cap_and_fact_cap_mark_truncated()
    {
        var g = new Graph();
        var a = g.Entity("Dupla A");
        var b = g.Entity("Dupla B");
        for (var i = 0; i <= MemoryMapService.MaxLinks; i++)
            g.Link(a, "KNOWS", b, g.Memory($"Dupla A e Dupla B {i}"));

        var map = g.Build();

        Assert.True(map.Truncated);
        Assert.Equal(MemoryMapService.MaxLinks, map.Links.Count);
    }

    [Fact]
    public void Fact_cap_keeps_the_most_recent_memories()
    {
        var g = new Graph();
        var oldest = g.Memory("Memória antiga", Now.AddYears(-1));
        for (var i = 0; i < MemoryMapService.MaxFacts; i++)
            g.Memory($"Lembrança recente {i}", Now.AddMinutes(-i - 1));

        var map = g.Build();

        Assert.True(map.Truncated);
        Assert.Empty(map.Unlinked.Where(f => f.Id == oldest.Id));
        Assert.Equal(MemoryMapService.MaxFacts, map.Unlinked.Count);
    }

    [Fact]
    public void Ordinary_entity_is_not_marked_as_owner()
    {
        var g = new Graph();
        var ana = g.Entity("Ana Souza");
        var clinic = g.Entity("Clínica Central");
        g.Link(ana, "WORKS_AT", clinic, g.Memory("Ana trabalha na Clínica Central."));

        var node = g.Build().Nodes.Single(n => n.Id == ana.Id);

        Assert.False(node.IsOwner);
    }

    [Fact]
    public void Owner_is_marked_by_the_shared_identification_and_is_never_a_mention()
    {
        var g = new Graph();
        var owner = g.Entity(MemoryHybridRetriever.PersonalHubName, "person");
        var ana = g.Entity("Ana Souza");
        g.Link(owner, "FRIEND_OF", ana, g.Memory("Ana é amiga de casa."));
        g.Memory($"Hoje {MemoryHybridRetriever.PersonalHubName} falou com Ana Souza.");

        var nodes = g.Build().Nodes;

        var ownerNode = nodes.Single(n => n.Id == owner.Id);
        Assert.True(ownerNode.IsOwner);
        Assert.Equal(MemoryHybridRetriever.IsPersonalHub(ownerNode.Name), ownerNode.IsOwner);
        Assert.Empty(ownerNode.Mentions);
        Assert.Single(nodes.Single(n => n.Id == ana.Id).Mentions);
        Assert.False(nodes.Single(n => n.Id == ana.Id).IsOwner);
    }

    [Fact]
    public void Emoji_and_long_names_are_kept_as_given()
    {
        var g = new Graph();
        var name = "🌟 " + new string('x', 150);
        var entity = g.Entity(name);
        g.Memory($"{name} chegou");

        var node = Assert.Single(g.Build().Nodes);

        Assert.Equal(entity.Id, node.Id);
        Assert.Equal(name, node.Name);
        Assert.Single(node.Mentions);
    }
}
