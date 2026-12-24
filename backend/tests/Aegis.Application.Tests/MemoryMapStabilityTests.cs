// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using Aegis.Application.Memory;
using Xunit;
namespace Aegis.Application.Tests;
// Stability of the groups without stored state: a change leaves the groups it does not touch with the same key, members
// and order. Invented data only. Limits are written in docs/v0.10.0/mapa-da-memoria.md.
public sealed class MemoryMapStabilityTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private sealed class Lab
    {
        private int next = 1;
        public Guid Owner { get; }
        public List<MemoryMapGroups.Entity> Entities { get; } = [];
        public List<MemoryMapGroups.Claim> Claims { get; } = [];
        public List<MemoryMapGroups.Bond> Bonds { get; } = [];
        public Guid[] Classes { get; }
        public Guid[] Relatives { get; }

        public Lab(bool furnished = true)
        {
            Owner = Add("Dono", "person");
            if (!furnished) { Classes = []; Relatives = []; return; }
            Classes = [Add("Turma A", "event"), Add("Turma B", "event"), Add("Turma C", "event")];
            for (var i = 0; i < 30; i++) Told(Now.AddDays(-40 - i), Owner, Add($"Aluno {i:D2}"), Classes[i % 3]);
            Relatives = Enumerable.Range(0, 5).Select(i => Add($"Parente {i}")).ToArray();
            foreach (var relative in Relatives) Bonds.Add(new(Owner, relative, "PARENT_OF", Now.AddDays(-400), true));
        }

        public Guid Add(string name, string? type = "person")
        {
            var id = new Guid(next++, 0, 0, new byte[8]);
            Entities.Add(new(id, name, type?.ToUpperInvariant()));
            return id;
        }

        public Guid Told(DateTimeOffset day, params Guid[] people)
        {
            var id = new Guid(next++, 1, 0, new byte[8]);
            Claims.Add(new(id, $"claim-{id:N}", day, true, people.Select(p => (p, "")).ToArray()));
            return id;
        }

        // Claims about the scene of a band, one per day, as in the other tests.
        public Guid[] Scene(Random random, int claims, params (string Name, string Type)[] people)
        {
            var ids = people.Select(p => Add(p.Name, p.Type)).ToArray();
            for (var i = 0; i < claims; i++) Told(Now.AddDays(-i - 1), ids.OrderBy(_ => random.Next()).Take(random.Next(2, 4)).ToArray());
            return ids;
        }

        public MemoryMapGroups.Result Run(DateTimeOffset? at = null) =>
            MemoryMapGroups.Build(Claims, Bonds, Entities, new HashSet<Guid> { Owner }, at ?? Now);
    }

    private static readonly (string, string)[] Band =
        [("Ana Lima", "person"), ("Bruno Reis", "person"), ("Violão", "thing"), ("Bateria", "thing"), ("Canção Azul", "thing"), ("Show Verão", "event"), ("Estúdio Norte", "place")];
    private static readonly (string, string)[] Course =
        [("Professora Helena", "person"), ("Colega Tiago", "person"), ("Álgebra", "project"), ("Prova Final", "event"), ("Sala Quatro", "place"), ("Turma Noite", "organization"), ("Lucas Melo", "person")];

    private static List<(string Key, string Members)> Snapshot(MemoryMapGroups.Result result, params string[] except) =>
        result.Groups.Where(g => !except.Contains(g.Key)).Select(g => (g.Key, string.Join(',', g.Members.Order()))).ToList();

    // Every group that was there and is not named as touched keeps key, members and its place in the order.
    private static void AssertUntouched(MemoryMapGroups.Result before, MemoryMapGroups.Result after, params string[] touched)
    {
        var expected = Snapshot(before, touched);
        var actual = Snapshot(after, touched).Where(g => expected.Any(e => e.Key == g.Key)).ToList();
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void The_base_world_has_class_family_and_theme_groups()
    {
        var lab = new Lab();
        lab.Scene(new Random(8), 40, Band);
        var result = lab.Run();
        Assert.Equal(3, result.Groups.Count(g => g.Kind == "entity"));
        Assert.Contains(result.Groups, g => g.Key == "b:family");
        Assert.Single(result.Groups, g => g.Kind == "theme");
    }

    // Two communities that get a new link between them: the other groups do not move, and the themes keep their keys.
    [Fact]
    public void A_new_link_between_two_communities_leaves_the_other_groups_and_the_theme_keys()
    {
        var lab = new Lab();
        var random = new Random(8);
        var band = lab.Scene(random, 40, Band);
        var course = lab.Scene(random, 40, Course);
        var before = lab.Run();
        Assert.Equal(2, before.Groups.Count(g => g.Kind == "theme"));

        lab.Told(Now.AddHours(-2), band[0], course[0]);
        var after = lab.Run();

        AssertUntouched(before, after, before.Groups.Where(g => g.Kind == "theme").Select(g => g.Key).ToArray());
        Assert.Equal(before.Groups.Where(g => g.Kind == "theme").Select(g => g.Key).Order(), after.Groups.Where(g => g.Kind == "theme").Select(g => g.Key).Order());
        foreach (var theme in before.Groups.Where(g => g.Kind == "theme"))
            Assert.Equal(theme.Members.Order(), after.Groups.Single(g => g.Key == theme.Key).Members.Order());
    }

    // An entity promoted at the checkpoint keeps its group while its score stays at least Low, even when it falls under the bar a
    // newcomer needs. Here a satellite becomes busy elsewhere in December, so two of the five claims stop being the entity's own.
    [Fact]
    public void An_entity_promoted_at_the_checkpoint_stays_when_its_score_falls_under_the_bar_but_a_newcomer_is_not_promoted()
    {
        var recorded = new Lab();
        var promoted = Build(recorded, Now.AddDays(-50));
        var key = $"e:{promoted.Person:D}";
        Assert.Contains(promoted.Before.Groups, g => g.Key == key);
        // The satellite is told about with other people in December: the person keeps three own claims (score 3, above Low = 2.8).
        Assert.Contains(promoted.After.Groups, g => g.Key == key);
        AssertUntouched(promoted.Before, promoted.After, key, "t:PERSON");

        // The same facts recorded only now (an import today) were not known at the checkpoint: the bar of a newcomer applies.
        var imported = new Lab();
        var newcomer = Build(imported, Now.AddHours(-1));
        Assert.Contains(newcomer.Before.Groups, g => g.Key == $"e:{newcomer.Person:D}");
        Assert.DoesNotContain(newcomer.After.Groups, g => g.Key == $"e:{newcomer.Person:D}");
    }

    private static (Guid Person, MemoryMapGroups.Result Before, MemoryMapGroups.Result After) Build(Lab lab, DateTimeOffset recorded)
    {
        var person = lab.Add("Helena Rocha");
        var satellite = lab.Add("Yara Moura");
        void Claim(int day, params Guid[] people) =>
            lab.Claims.Add(new(Guid.NewGuid(), $"claim-{lab.Claims.Count}", Now.AddDays(-day), true, people.Select(p => (p, "")).ToArray(), 1.0, Now.AddDays(-day), recorded));
        for (var i = 0; i < 3; i++) Claim(50 + i, lab.Owner, person);
        for (var i = 0; i < 2; i++) Claim(53 + i, lab.Owner, person, satellite);
        var before = lab.Run();
        var others = Enumerable.Range(0, 3).Select(i => lab.Add($"Zeca {i}")).ToArray();
        for (var i = 0; i < 10; i++) lab.Told(Now.AddHours(-i - 1), lab.Owner, satellite, others[i % 3]);
        return (person, before, lab.Run());
    }

    // A challenger for the last featured place wins only by a margin of one fifth; a holder of the checkpoint keeps it before that.
    [Fact]
    public void A_challenger_takes_the_last_featured_place_only_by_the_margin()
    {
        var lab = new Lab(false);
        // Thirteen bond groups of four people. Facts (claims that touch the members) fall by two per group: 40, 38 ... 16.
        // Each member's claims sit on two days only, so nobody becomes an entity group. The people's own kind takes one place.
        var groupMembers = new List<Guid[]>();
        for (var k = 0; k < 13; k++)
        {
            var kind = $"TIPO{(char)('A' + k)}_DE";
            var members = Enumerable.Range(0, 4).Select(i => lab.Add($"Membro {k}-{i}", "pessoa")).ToArray();
            foreach (var member in members) lab.Bonds.Add(new(lab.Owner, member, kind, Now.AddDays(-400), true));
            for (var f = 0; f < 40 - 2 * k; f++) lab.Told(Now.AddDays(-40 - f % 2), lab.Owner, members[f % 4]);
            groupMembers.Add(members);
        }
        var lastFeatured = "b:TIPOK_DE";
        var challenger = "b:TIPOL_DE";
        var before = lab.Run();
        Assert.True(before.Groups.Count(g => g.Featured) == 12 && before.Groups.Any(g => g.Key == lastFeatured && g.Featured),
            string.Join(' ', before.Groups.Select(g => $"{g.Key}{(g.Featured ? "*" : "")}:{g.Members.Count}")));
        Assert.DoesNotContain(before.Groups, g => g.Key == challenger && g.Featured);

        // Three more facts put the challenger at 21 against 20: ahead, but not by a fifth. The holder keeps the place.
        for (var f = 0; f < 3; f++) lab.Told(Now.AddHours(-f - 1), lab.Owner, groupMembers[11][f % 4]);
        var close = lab.Run();
        Assert.Contains(close.Groups, g => g.Key == lastFeatured && g.Featured);
        Assert.DoesNotContain(close.Groups, g => g.Key == challenger && g.Featured);
        Assert.Equal(12, close.Groups.Count(g => g.Featured));

        // Six more (24 >= 1.2 x 20) win the place.
        for (var f = 3; f < 6; f++) lab.Told(Now.AddHours(-f - 1), lab.Owner, groupMembers[11][f % 4]);
        var clear = lab.Run();
        Assert.Contains(clear.Groups, g => g.Key == challenger && g.Featured);
        Assert.DoesNotContain(clear.Groups, g => g.Key == lastFeatured && g.Featured);
        Assert.Equal(12, clear.Groups.Count(g => g.Featured));
    }

    // An old history imported today: its evidence is old (many days), but it is new to the checkpoint. What was there stays.
    [Fact]
    public void An_old_history_imported_today_leaves_the_existing_groups_as_they_were()
    {
        var lab = new Lab();
        lab.Scene(new Random(8), 40, Band);
        var before = lab.Run();

        var newcomer = lab.Add("Otávio Brandão");
        for (var i = 0; i < 12; i++)
        {
            var id = new Guid(9000 + i, 1, 0, new byte[8]);
            // Told long ago (first evidence), recorded now (imported today).
            lab.Claims.Add(new(id, $"import-{i}", Now.AddDays(-700 + i * 30), true, new[] { (lab.Owner, ""), (newcomer, "") }, 1.0, Now.AddDays(-700 + i * 30), Now.AddHours(-1)));
        }
        var after = lab.Run();

        Assert.Contains(after.Groups, g => g.Key == $"e:{newcomer:D}");
        AssertUntouched(before, after, $"e:{newcomer:D}", "t:PERSON");
    }

    // A correction moves one student from the class a claim named wrongly to the right one: only those two classes change.
    [Fact]
    public void Corrected_old_data_changes_only_what_it_touches()
    {
        var lab = new Lab();
        lab.Scene(new Random(8), 40, Band);
        var before = lab.Run();

        var wrong = lab.Claims.First(c => c.Participants.Any(p => p.Entity == lab.Classes[0]));
        var student = wrong.Participants.Single(p => p.Entity != lab.Owner && p.Entity != lab.Classes[0]).Entity;
        lab.Claims.Remove(wrong);
        lab.Claims.Add(new(Guid.NewGuid(), "corrected-claim", wrong.Told, true, new[] { (lab.Owner, ""), (student, ""), (lab.Classes[1], "") }));
        var after = lab.Run();

        AssertUntouched(before, after, $"e:{lab.Classes[0]:D}", $"e:{lab.Classes[1]:D}");
        Assert.DoesNotContain(student, after.Groups.Single(g => g.Key == $"e:{lab.Classes[0]:D}").Members);
        Assert.Contains(student, after.Groups.Single(g => g.Key == $"e:{lab.Classes[1]:D}").Members);
    }

    // An important entity forgotten (its entity and every claim about it): the other groups do not move.
    [Fact]
    public void Forgetting_an_important_entity_leaves_the_other_groups_as_they_were()
    {
        var lab = new Lab();
        lab.Scene(new Random(8), 40, Band);
        var before = lab.Run();
        var forgotten = $"e:{lab.Classes[0]:D}";

        lab.Claims.RemoveAll(c => c.Participants.Any(p => p.Entity == lab.Classes[0]));
        lab.Entities.RemoveAll(e => e.Id == lab.Classes[0]);
        var after = lab.Run();

        Assert.DoesNotContain(after.Groups, g => g.Key == forgotten);
        AssertUntouched(before, after, forgotten);
    }

    // A relation that ends: the person leaves the bond group and stays an entity; the group keeps its key, the others do not move.
    [Fact]
    public void An_ended_relation_removes_one_member_and_leaves_the_other_groups_as_they_were()
    {
        var lab = new Lab();
        lab.Scene(new Random(8), 40, Band);
        var before = lab.Run();
        var leaver = lab.Relatives[0];

        lab.Bonds.RemoveAll(b => b.Object == leaver);
        lab.Bonds.Add(new(lab.Owner, leaver, "PARENT_OF", Now.AddDays(-400), false));
        var after = lab.Run();

        Assert.Equal(before.Groups.Single(g => g.Key == "b:family").Members.Where(m => m != leaver).Order(), after.Groups.Single(g => g.Key == "b:family").Members.Order());
        AssertUntouched(before, after, "b:family");
    }

    // Set 13 at the pure level: everything recorded in one day, evidence over two years. The groups form from the evidence days.
    [Fact]
    public void A_history_recorded_in_one_day_with_evidence_over_two_years_forms_its_groups()
    {
        var lab = new Lab();
        lab.Claims.Clear();
        var random = new Random(13);
        var ids = Band.Select(p => lab.Add(p.Item1, p.Item2)).ToArray();
        for (var i = 0; i < 60; i++)
        {
            var told = Now.AddDays(-i * 12 - 1);
            lab.Claims.Add(new(new Guid(7000 + i, 1, 0, new byte[8]), $"imp-{i}", Now.AddHours(-1), true,
                ids.OrderBy(_ => random.Next()).Take(3).Select(p => (p, "")).ToArray(), 1.0, told, Now.AddHours(-1)));
        }
        var result = lab.Run();
        Assert.Single(result.Groups, g => g.Kind == "theme");
    }
}
