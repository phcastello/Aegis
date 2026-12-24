// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Diagnostics;
using System.Text.Json;
using Aegis.Application.Memory;
using Aegis.Domain.Entities;
using Xunit;
namespace Aegis.Application.Tests;
// Invented data only. Synthetic sets 1 to 8 of docs/v0.10.0/mapa-da-memoria.md, run on the pure builder.
public sealed class MemoryMapGroupsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private sealed class World
    {
        private int next = 1;
        public Guid Owner { get; }
        public List<MemoryMapGroups.Entity> Entities { get; } = [];
        public List<MemoryMapGroups.Claim> Claims { get; } = [];
        public List<MemoryMapGroups.Bond> Bonds { get; } = [];

        public World() { Owner = Add("Dono", "person"); }

        public Guid Add(string name, string? type = "person")
        {
            var id = new Guid(next++, 0, 0, new byte[8]);
            Entities.Add(new(id, name, type?.ToUpperInvariant()));
            return id;
        }

        // One claim told on its own day, so day counts follow the claim count unless the test says otherwise.
        public Guid Claim(params Guid[] people) => ClaimOn(Now.AddDays(-Claims.Count - 1), people);

        public Guid ClaimOn(DateTimeOffset told, params Guid[] people)
        {
            var id = new Guid(next++, 1, 0, new byte[8]);
            Claims.Add(new(id, $"claim-{id:N}", told, true, people.Select(p => (p, "")).ToArray()));
            return id;
        }

        public Guid ClaimWeighted(double weight, params Guid[] people)
        {
            var id = new Guid(next++, 1, 0, new byte[8]);
            Claims.Add(new(id, $"claim-{id:N}", Now.AddDays(-Claims.Count - 1), true, people.Select(p => (p, "")).ToArray(), weight));
            return id;
        }
        public void ClaimWithRoles(params (Guid Person, string Role)[] people) =>
            Claims.Add(new(new Guid(next++, 1, 0, new byte[8]), $"claim-{next}", Now.AddDays(-Claims.Count - 1), true, people.Select(p => (p.Person, p.Role)).ToArray()));

        public void Link(Guid a, Guid b, string predicate, DateTimeOffset? createdAt = null) =>
            Bonds.Add(new(a, b, predicate, createdAt ?? Now.AddDays(-400), true));

        public MemoryMapGroups.Result Run() => MemoryMapGroups.Build(Claims, Bonds, Entities, new HashSet<Guid> { Owner }, Now);
    }

    private static List<Guid> Members(MemoryMapGroups.Result result, string key) =>
        result.Groups.Single(g => g.Key == key).Members.ToList();

    // Days are the days claims were first told: one day repeated many times is one day, however recently it was confirmed.
    [Fact]
    public void Days_count_the_first_day_a_claim_was_told_not_the_last()
    {
        var spread = new World();
        var rosa = spread.Add("Rosa Lima");
        for (var i = 0; i < 30; i++)
            spread.Claims.Add(new(new Guid(i + 1, 2, 0, new byte[8]), $"fact-{i}", Now, true,
                new[] { (spread.Owner, ""), (rosa, "") }, 1.0, Now.AddDays(-i - 1)));
        Assert.Contains(spread.Run().Groups, g => g.Key == $"e:{rosa:D}");

        var oneDay = new World();
        var lia = oneDay.Add("Lia Matos");
        for (var i = 0; i < 30; i++)
            oneDay.Claims.Add(new(new Guid(i + 1, 2, 0, new byte[8]), $"fact-{i}", Now.AddDays(-i - 1), true,
                new[] { (oneDay.Owner, ""), (lia, "") }, 1.0, Now.AddDays(-1)));
        Assert.DoesNotContain(oneDay.Run().Groups, g => g.Key == $"e:{lia:D}");
    }

    // Synthetic set 17: a third person's family. Nobody becomes the owner's family because the bonds are not with the owner.
    [Fact]
    public void A_third_persons_family_does_not_become_the_owners_family()
    {
        var w = new World();
        var mother = w.Add("Marina Dias");
        var child = w.Add("Fernanda Dias");
        var father = w.Add("Gil Dias");
        for (var i = 0; i < 6; i++)
        {
            w.ClaimWithRoles((mother, "mãe"), (child, "filha"));
            w.ClaimWithRoles((father, "pai"), (child, "filho"));
        }

        var result = w.Run();

        Assert.DoesNotContain(result.Groups, g => g.Kind == "bond");
        Assert.DoesNotContain(result.Groups, g => g.Members.Contains(mother) && g.Kind == "bond");
    }

    // Stability: an isolated entity arriving and an irrelevant fact between strangers leave existing groups as they were.
    [Fact]
    public void Isolated_entity_and_irrelevant_fact_leave_existing_groups_unchanged()
    {
        var w = new World();
        var helena = w.Add("Helena Rocha");
        for (var i = 0; i < 30; i++) w.Claim(w.Owner, helena);
        var before = Snapshot(w.Run());
        Assert.Contains(before, g => g.StartsWith($"e:{helena:D}: "));

        w.Add("Ilha Isolada", "place");
        Assert.Equal(before, Snapshot(w.Run()));

        var stranger = w.Add("Teo Campos");
        var other = w.Add("Vera Pires");
        w.Claim(stranger, other);
        Assert.Equal(before, Snapshot(w.Run()));
    }

    private static List<string> Snapshot(MemoryMapGroups.Result result) =>
        result.Groups.Where(g => g.Kind == "entity").Select(g => $"{g.Key}: {string.Join(',', g.Members)}").ToList();

    // 1) A gardener with 300 plant facts: plants are things, not groups of their own.
    [Fact]
    public void Gardener_plants_do_not_form_entity_groups()
    {
        var w = new World();
        for (var i = 0; i < 300; i++)
            w.Claim(w.Owner, w.Add($"Planta {i}", "plant"));

        var result = w.Run();

        Assert.DoesNotContain(result.Groups, g => g.Kind == "entity");
        Assert.Contains(result.Groups, g => g.Key == "t:PLANT");
    }

    // 2) A teacher with 40 students in 3 classes: each class is a group and its students are members.
    [Fact]
    public void Teacher_classes_are_groups_and_their_students_are_members()
    {
        var w = new World();
        var classes = new[] { w.Add("Turma A", "event"), w.Add("Turma B", "event"), w.Add("Turma C", "event") };
        var students = new List<(Guid Id, Guid Class)>();
        for (var i = 0; i < 40; i++)
        {
            var student = w.Add($"Aluno {i:D2}");
            var cls = classes[i % 3];
            students.Add((student, cls));
            w.Claim(w.Owner, student, cls);
        }

        var result = w.Run();

        Assert.Equal(3, result.Groups.Count(g => g.Kind == "entity"));
        foreach (var cls in classes)
        {
            var members = Members(result, $"e:{cls:D}");
            Assert.Contains(cls, members);
            Assert.Equal(students.Where(s => s.Class == cls).Select(s => s.Id).Order(), members.Where(m => m != cls).Order());
            Assert.Equal($"e:{cls:D}", result.PrimaryKey[cls]);
        }
    }

    // 3) An owner of a company with 12 clients: the company is one group with all of its clients.
    [Fact]
    public void Company_with_twelve_clients_is_one_group_with_all_of_them()
    {
        var w = new World();
        var company = w.Add("Empresa Norte", "place");
        var clients = Enumerable.Range(0, 12).Select(i => w.Add($"Cliente {i}")).ToArray();
        foreach (var client in clients) w.Claim(w.Owner, client, company);
        // Fewer than 30 claims give no entity group at all: 18 more dated facts about the company keep the memory large enough.
        for (var i = 0; i < 18; i++) w.Claim(w.Owner, company);

        var result = w.Run();

        var group = Assert.Single(result.Groups, g => g.Kind == "entity");
        Assert.Equal(company, group.EntityId);
        Assert.Equal(13, group.Members.Count);
        Assert.All(clients, c => Assert.Equal(group.Key, result.PrimaryKey[c]));
    }

    // 4) A developer with 25 projects sharing 5 tools: no tool becomes a main group.
    [Fact]
    public void Developer_projects_sharing_five_tools_leave_the_tools_without_a_group()
    {
        var w = new World();
        var tools = Enumerable.Range(0, 5).Select(i => w.Add($"Ferramenta {i}", "tool")).ToArray();
        var projects = Enumerable.Range(0, 25).Select(i => w.Add($"Projeto {i}", "project")).ToArray();
        foreach (var project in projects)
            foreach (var tool in tools) w.Claim(w.Owner, project, tool);

        var result = w.Run();

        Assert.DoesNotContain(result.Groups, g => g.Kind == "entity");
        Assert.All(tools, t => Assert.False(result.PrimaryKey.ContainsKey(t)));
        Assert.Equal(25, Members(result, "t:PROJECT").Count);
    }

    // 5) One person with 30 episodes and no other link: must become a group.
    [Fact]
    public void Person_with_thirty_episodes_and_no_other_link_becomes_a_group()
    {
        var w = new World();
        var person = w.Add("Helena Rocha");
        for (var i = 0; i < 30; i++) w.Claim(w.Owner, person);

        var result = w.Run();

        var group = Assert.Single(result.Groups, g => g.Kind == "entity");
        Assert.Equal(person, group.EntityId);
    }

    // 6) Fifty repeated evidences of one fact: must not become a group. Evidence of one claim shares one identity key.
    [Fact]
    public void Fifty_repeated_evidences_of_one_claim_do_not_form_a_group()
    {
        var w = new World();
        var a = w.Add("Ricardo Lemos");
        var b = w.Add("Sofia Lemos");
        for (var i = 0; i < 50; i++)
            w.Claims.Add(new(new Guid(900 + i, 2, 0, new byte[8]), "same-fact", Now.AddDays(-i - 1), true,
                new[] { (w.Owner, ""), (a, ""), (b, "") }));

        var result = w.Run();

        Assert.DoesNotContain(result.Groups, g => g.Kind == "entity");
    }

    // 7) A random graph without structure: the entity groups stay within the limit, no explosion.
    [Fact]
    public void Random_graph_without_structure_keeps_entity_groups_within_the_limit()
    {
        var random = new Random(7);
        var w = new World();
        var ids = Enumerable.Range(0, 400).Select(i => w.Add($"Pessoa {i:D3}")).ToArray();
        for (var i = 0; i < 1000; i++)
        {
            var picks = ids.OrderBy(_ => random.Next()).Take(2 + random.Next(2)).ToArray();
            w.Claim(picks);
        }

        var result = w.Run();

        Assert.True(result.Groups.Count(g => g.Kind == "entity") <= 8);
        Assert.All(result.Groups, g => Assert.All(g.Members, m => Assert.Contains(m, ids)));
    }

    // Story: a family and a friend group come from current bonds with the owner, one group each, and only at four people.
    [Fact]
    public void Four_current_family_bonds_make_a_family_group_and_three_do_not()
    {
        var w = new World();
        var family = Enumerable.Range(0, 4).Select(i => w.Add($"Parente {i}")).ToArray();
        var friends = Enumerable.Range(0, 3).Select(i => w.Add($"Amigo {i}")).ToArray();
        foreach (var p in family) w.Link(w.Owner, p, "PARENT_OF");
        foreach (var p in friends) w.Link(p, w.Owner, "FRIEND_OF");
        var ended = w.Add("Antigo Parente");
        w.Bonds.Add(new(w.Owner, ended, "SIBLING_OF", Now.AddDays(-400), false));

        var result = w.Run();

        var familyGroup = Assert.Single(result.Groups, g => g.Key == "b:family");
        Assert.Equal("Família", familyGroup.Label);
        Assert.Equal(family.Order(), familyGroup.Members.Order());
        Assert.DoesNotContain(result.Groups, g => g.Key == "b:friends");
        Assert.Equal("b:family", result.PrimaryKey[family[0]]);
    }

    [Fact]
    public void A_bond_of_half_weight_does_not_count_toward_a_bond_group()
    {
        var w = new World();
        foreach (var i in Enumerable.Range(0, 4)) w.Bonds.Add(new(w.Owner, w.Add($"Possivel {i}"), "SIBLING_OF", Now.AddDays(-5), true, 0.5));

        Assert.DoesNotContain(w.Run().Groups, g => g.Kind == "bond");
    }

    // Story: an ended bond leaves the group, and the person stays as a node (checked at service level too).
    [Fact]
    public void Adding_or_removing_one_claim_or_link_changes_no_other_group()
    {
        var w = new World();
        var classes = new[] { w.Add("Turma A", "event"), w.Add("Turma B", "event") };
        for (var i = 0; i < 20; i++)
        {
            var student = w.Add($"Aluno {i:D2}");
            w.Claim(w.Owner, student, classes[i % 2]);
        }
        var before = w.Run();

        // A type with fewer than six members, so adding these two cannot change any type group either.
        var stranger1 = w.Add("Visitante X", "guest");
        var stranger2 = w.Add("Visitante Y", "guest");
        var extra = w.Claim(stranger1, stranger2);
        w.Link(stranger1, stranger2, "KNOWS");
        var after = w.Run();

        foreach (var group in before.Groups)
        {
            var same = after.Groups.Single(g => g.Key == group.Key);
            Assert.Equal(group.Members.Order(), same.Members.Order());
            Assert.Equal(group.Label, same.Label);
        }
        Assert.Equal(before.Groups.Count, after.Groups.Count(g => before.Groups.Any(b => b.Key == g.Key)));

        w.Claims.RemoveAll(c => c.Id == extra);
        w.Bonds.RemoveAll(b => b.Subject == stranger1 && b.Object == stranger2);
        Assert.Equal(Signature(before), Signature(w.Run()));
    }

    [Fact]
    public void Same_data_in_any_order_gives_the_same_groups()
    {
        var w = new World();
        var company = w.Add("Empresa Sul", "place");
        var clients = Enumerable.Range(0, 12).Select(i => w.Add($"Cliente {i}")).ToArray();
        foreach (var client in clients) w.Claim(w.Owner, client, company);
        var first = w.Run();

        var reversedClaims = w.Claims.AsEnumerable().Reverse().ToList();
        var reversedEntities = w.Entities.AsEnumerable().Reverse().ToList();
        var second = MemoryMapGroups.Build(reversedClaims, w.Bonds.AsEnumerable().Reverse().ToList(), reversedEntities,
            new HashSet<Guid> { w.Owner }, Now);

        Assert.Equal(Signature(first), Signature(second));
        Assert.Equal(first.PrimaryKey.OrderBy(kv => kv.Key), second.PrimaryKey.OrderBy(kv => kv.Key));
    }

    private static string[] Signature(MemoryMapGroups.Result result) =>
        result.Groups.Select(g => $"{g.Key}|{g.Label}|{string.Join(',', g.Members.Order())}").Order().ToArray();

    [Fact]
    public void Small_memory_with_fewer_than_thirty_claims_has_no_entity_group()
    {
        var w = new World();
        var person = w.Add("Dora Pires");
        for (var i = 0; i < 29; i++) w.Claim(w.Owner, person);

        Assert.DoesNotContain(w.Run().Groups, g => g.Kind == "entity");
    }

    // Any predicate shared by four people with the owner forms its own bond group; three do not.
    [Fact]
    public void Any_bond_word_shared_by_four_people_forms_its_own_group()
    {
        var w = new World();
        var mentees = Enumerable.Range(0, 4).Select(i => w.Add($"Aprendiz {i}")).ToArray();
        var few = Enumerable.Range(0, 3).Select(i => w.Add($"Outra {i}")).ToArray();
        foreach (var p in mentees) w.Link(w.Owner, p, "MENTOR_OF");
        foreach (var p in few) w.Link(w.Owner, p, "ADMIRA");
        var result = w.Run();
        var group = Assert.Single(result.Groups, g => g.Key == "b:MENTOR_OF");
        Assert.Equal("bond", group.Kind);
        Assert.Equal("Mentor Of", group.Label);
        Assert.DoesNotContain(result.Groups, g => g.Key == "b:ADMIRA");
    }

    // A claim with a third person is not a bond with the owner, even when its role is a bond word.
    [Fact]
    public void Claim_with_three_people_is_not_a_bond()
    {
        var w = new World();
        var people = Enumerable.Range(0, 4).Select(i => w.Add($"Pessoa {i}")).ToArray();
        foreach (var p in people) w.ClaimWithRoles((w.Owner, ""), (p, "FILHO"), (w.Add($"Terceira {p}"), ""));
        Assert.DoesNotContain(w.Run().Groups, g => g.Kind == "bond");
        // The same claim with only two people does make the bond.
        var pair = Enumerable.Range(0, 4).Select(i => w.Add($"Par {i}")).ToArray();
        foreach (var p in pair) w.ClaimWithRoles((w.Owner, ""), (p, "FILHO"));
        Assert.Contains(w.Run().Groups, g => g.Key == "b:family");
    }

    // Two ways of writing the same type share one group, and anchors are not counted in it.
    [Fact]
    public void Portuguese_and_english_type_words_share_one_type_group()
    {
        var w = new World();
        for (var i = 0; i < 3; i++) w.Add($"Game {i}", "VIDEO_GAME");
        for (var i = 0; i < 3; i++) w.Add($"Jogo {i}", "Jogo");
        var result = w.Run();
        var group = Assert.Single(result.Groups, g => g.Key == "t:GAME");
        Assert.Equal("Jogos", group.Label);
        Assert.Equal(6, group.Members.Count);
        Assert.DoesNotContain(result.Groups, g => g.Key == "t:JOGO");
    }

    // Things the owner uses or plays are grouped by their kind; only someone, or a word like "family", makes a bond.
    [Fact]
    public void A_role_word_of_a_thing_is_not_a_bond()
    {
        var w = new World();
        for (var i = 0; i < 5; i++) w.Bonds.Add(new(w.Owner, w.Add($"Ferramenta {i}", "objeto"), "USAVA", Now.AddDays(-9), true));
        for (var i = 0; i < 4; i++) w.Bonds.Add(new(w.Add($"Parentes {i}", "grupo"), w.Owner, "TIOS_DE", Now.AddDays(-9), true));
        var bond = Assert.Single(w.Run().Groups, g => g.Kind == "bond");
        Assert.Equal("Família", bond.Label);
    }

    // An unknown kind works: it keeps its own words and its caption is the kind in title case, in the plural when that is only an "s".
    [Fact]
    public void An_unknown_kind_forms_its_own_group_captioned_by_its_words()
    {
        var w = new World();
        for (var i = 0; i < 6; i++) w.Add($"Cultivar {i}", "Garden Plant");
        var group = Assert.Single(w.Run().Groups, g => g.Kind == "type");
        Assert.Equal("t:GARDEN_PLANT", group.Key);
        Assert.Equal("Garden Plant", group.Label);
    }

    // A scene: people of several kinds who share claims among themselves, one claim per day, seeded and invented.
    private static Guid[] Scene(World w, Random random, int claims, Guid? always, params (string Name, string Type)[] people)
    {
        var ids = people.Select(p => w.Add(p.Name, p.Type)).ToArray();
        Share(w, random, claims, ids, always);
        return ids;
    }

    // Claims among existing people; `always` joins every claim (for a universal entity).
    private static void Share(World w, Random random, int claims, Guid[] ids, Guid? always)
    {
        for (var i = 0; i < claims; i++)
        {
            var pick = ids.OrderBy(_ => random.Next()).Take(random.Next(2, 4)).ToList();
            if (always is { } a) pick.Add(a);
            w.ClaimOn(Now.AddDays(-i - 1), pick.ToArray());
        }
    }

    private static readonly (string, string)[] Band =
        [("Ana Lima", "person"), ("Bruno Reis", "person"), ("Violão", "thing"), ("Bateria", "thing"), ("Canção Azul", "thing"), ("Show Verão", "event"), ("Estúdio Norte", "place")];
    private static readonly (string, string)[] Course =
        [("Professora Helena", "person"), ("Colega Tiago", "person"), ("Álgebra", "project"), ("Prova Final", "event"), ("Sala Quatro", "place"), ("Turma Noite", "organization"), ("Lucas Melo", "person")];
    private static readonly (string, string)[] Sport =
        [("Time Azul", "organization"), ("Goleiro Rui", "person"), ("Atacante Bia", "person"), ("Campeonato", "event"), ("Estádio Leste", "place"), ("Chuteira", "thing"), ("Técnico Joel", "person")];

    private static List<MemoryMapGroup> Themes(MemoryMapGroups.Result result) => result.Groups.Where(g => g.Kind == "theme").ToList();

    // 8) Scenes with different kinds (band, course, sport) become one theme each, named by their members.
    [Fact]
    public void Scenes_with_several_kinds_become_one_theme_each()
    {
        var w = new World();
        var random = new Random(8);
        var scenes = new[] { Scene(w, random, 40, null, Band), Scene(w, random, 40, null, Course), Scene(w, random, 40, null, Sport) };
        var themes = Themes(w.Run());
        Assert.Equal(3, themes.Count);
        foreach (var scene in scenes)
            Assert.Contains(themes, t => t.Members.Count(m => scene.Contains(m)) * 10 >= scene.Length * 8);
        Assert.All(themes, t => Assert.True(t.Label.Length is > 0 and <= 40));
    }

    // 9) A universal entity (a language used by everyone) does not glue two scenes into one theme.
    [Fact]
    public void Universal_entity_does_not_glue_two_scenes()
    {
        var w = new World();
        var random = new Random(9);
        var language = w.Add("Português", "language");
        var first = Scene(w, random, 40, language, Band);
        var second = Scene(w, random, 40, language, Sport);
        var themes = Themes(w.Run());
        Assert.DoesNotContain(themes, t => t.Members.Count(m => first.Contains(m)) >= 3 && t.Members.Count(m => second.Contains(m)) >= 3);
    }

    // 10) Two scenes that share two people: two themes, and the shared people are listed in both.
    [Fact]
    public void Overlapping_scenes_are_two_themes_with_shared_people_in_both()
    {
        var w = new World();
        var random = new Random(10);
        var first = Scene(w, random, 40, null, Band);
        var second = new[] { first[0], first[1] }.Concat(Course.Take(5).Select(p => w.Add(p.Item1, p.Item2))).ToArray();
        Share(w, random, 40, second, null);
        var themes = Themes(w.Run());
        Assert.Equal(2, themes.Count);
        Assert.Equal(2, themes.Count(t => t.Members.Contains(first[0])));
        Assert.Equal(2, themes.Count(t => t.Members.Contains(first[1])));
    }

    // 11) Homonyms in different scenes stay two different entities, each in its own theme.
    [Fact]
    public void Homonyms_in_different_scenes_stay_apart()
    {
        var w = new World();
        var random = new Random(11);
        var band = Scene(w, random, 40, null, Band);
        var course = Scene(w, random, 40, null, Course.Append(("Ana Lima", "person")).ToArray());
        var homonymBand = band[0];
        var homonymCourse = course[^1];
        var themes = Themes(w.Run());
        Assert.Contains(themes, t => t.Members.Contains(homonymBand) && !t.Members.Contains(homonymCourse));
        Assert.Contains(themes, t => t.Members.Contains(homonymCourse) && !t.Members.Contains(homonymBand));
    }

    // 13) Everything imported on one day: no theme and no entity group, because the facts come from one day only.
    [Fact]
    public void History_imported_in_one_day_makes_no_theme_or_entity_group()
    {
        var w = new World();
        var random = new Random(13);
        var ids = Band.Select(p => w.Add(p.Item1, p.Item2)).ToArray();
        for (var i = 0; i < 60; i++)
            w.ClaimOn(Now.AddHours(-1), ids.OrderBy(_ => random.Next()).Take(3).ToArray());
        var result = w.Run();
        Assert.Empty(Themes(result));
        Assert.DoesNotContain(result.Groups, g => g.Kind == "entity");
    }

    // 4) Developer: 25 projects share 5 tools. Tools form no group, and projects are not all glued into one theme.
    [Fact]
    public void Projects_sharing_tools_are_not_glued_into_one_theme()
    {
        var w = new World();
        var tools = Enumerable.Range(0, 5).Select(i => w.Add($"Ferramenta {i}", "tool")).ToArray();
        var projects = Enumerable.Range(0, 25).Select(i => w.Add($"Projeto {i:D2}", "project")).ToArray();
        var day = 0;
        foreach (var p in projects)
            foreach (var t in tools)
                w.ClaimOn(Now.AddDays(-++day), p, t);
        var result = w.Run();
        Assert.DoesNotContain(result.Groups, g => g.Key.StartsWith("e:", StringComparison.Ordinal) && tools.Contains(g.EntityId!.Value));
        Assert.DoesNotContain(Themes(result), t => t.Members.Count(m => projects.Contains(m)) >= 20);
    }

    // Stability: a clearly promoted entity group keeps its key and members when the month turns.
    [Fact]
    public void Clear_entity_group_keeps_key_and_members_when_the_month_turns()
    {
        var w = new World();
        var dora = w.Add("Dora Pires");
        var others = Enumerable.Range(0, 3).Select(i => w.Add($"Vizinho {i}")).ToArray();
        for (var i = 0; i < 40; i++) w.ClaimOn(Now.AddDays(-i - 1), w.Owner, dora, others[i % 3]);
        for (var i = 0; i < 10; i++) w.ClaimOn(Now.AddDays(-i - 1), w.Owner, others[i % 3]);
        var dec = MemoryMapGroups.Build(w.Claims, w.Bonds, w.Entities, new HashSet<Guid> { w.Owner }, Now);
        var jan = MemoryMapGroups.Build(w.Claims, w.Bonds, w.Entities, new HashSet<Guid> { w.Owner }, new DateTimeOffset(2027, 1, 3, 12, 0, 0, TimeSpan.Zero));
        var before = Assert.Single(dec.Groups, g => g.Key == $"e:{dora:D}");
        var after = Assert.Single(jan.Groups, g => g.Key == $"e:{dora:D}");
        Assert.Equal(before.Members.Order(), after.Members.Order());
    }

    // Comparison of theme methods on synthetic sets whose scenes are known. Numbers are printed for the docs.
    // recovered = known scenes with a theme holding at least 80 % of their people; glued = themes holding 3+ people of 2+ scenes.
    [Fact]
    public void Theme_methods_are_compared_on_known_scenes()
    {
        var sets = new List<(string Name, World W, List<Guid[]> Scenes)>();

        var s8 = new World(); var r8 = new Random(8);
        sets.Add(("8 scenes", s8, new List<Guid[]> { Scene(s8, r8, 40, null, Band), Scene(s8, r8, 40, null, Course), Scene(s8, r8, 40, null, Sport) }));

        var s9 = new World(); var r9 = new Random(9); var lang = s9.Add("Português", "language");
        sets.Add(("9 universal", s9, new List<Guid[]> { Scene(s9, r9, 40, lang, Band), Scene(s9, r9, 40, lang, Sport) }));

        var s10 = new World(); var r10 = new Random(10);
        var first10 = Scene(s10, r10, 40, null, Band);
        var second10 = new[] { first10[0], first10[1] }.Concat(Course.Take(5).Select(p => s10.Add(p.Item1, p.Item2))).ToArray();
        Share(s10, r10, 40, second10, null);
        sets.Add(("10 overlap", s10, new List<Guid[]> { first10, second10 }));

        var s11 = new World(); var r11 = new Random(11);
        var band11 = Scene(s11, r11, 40, null, Band);
        var course11 = Scene(s11, r11, 40, null, Course.Append(("Ana Lima", "person")).ToArray());
        sets.Add(("11 homonyms", s11, new List<Guid[]> { band11, course11 }));

        var s14 = new World(); var r14 = new Random(14);
        sets.Add(("14 owner in facts", s14, new List<Guid[]> { Scene(s14, r14, 40, s14.Owner, Band), Scene(s14, r14, 40, s14.Owner, Course), Scene(s14, r14, 40, s14.Owner, Sport) }));

        var s7 = new World(); var r7 = new Random(7);
        var randomPeople = Enumerable.Range(0, 30).Select(i => s7.Add($"Aleatória {i}")).ToArray();
        Share(s7, r7, 300, randomPeople, null);
        sets.Add(("7 random", s7, new List<Guid[]>()));

        var s18 = new World(); var r18 = new Random(18);
        var scale = Enumerable.Range(0, 6).Select(k => Scene(s18, r18, 300, null, Enumerable.Range(0, 15).Select(i => ($"Cena {k}-{i}", i % 3 == 0 ? "person" : i % 3 == 1 ? "thing" : "event")).ToArray())).ToList();
        sets.Add(("18 scale", s18, scale));

        var methods = new[] { MemoryMapGroups.ThemeMethod.Louvain, MemoryMapGroups.ThemeMethod.LabelPropagation, MemoryMapGroups.ThemeMethod.None };
        foreach (var (name, world, scenes) in sets)
        {
            foreach (var method in methods)
            {
                var row = Print(name, world, scenes, method, MemoryMapGroups.DefaultResolution);
                // The chosen method (Louvain at the default resolution) recovers every known scene and glues none, except the
                // overlap set, where a member listed by the overlap rule reaches three people of the second scene.
                if (method != MemoryMapGroups.ThemeMethod.Louvain) continue;
                Assert.Equal(row.Scenes, row.Recovered);
                if (name.StartsWith("10", StringComparison.Ordinal)) Assert.Equal(1, row.Glued);
                else Assert.Equal(0, row.Glued);
                if (name.StartsWith("7", StringComparison.Ordinal)) Assert.Equal(0, row.Themes);
            }
            foreach (var resolution in new[] { 0.5, 2.0 })
                Print(name, world, scenes, MemoryMapGroups.ThemeMethod.Louvain, resolution);
        }
    }

    private static (int Themes, int Recovered, int Scenes, int Glued) Print(string name, World world, List<Guid[]> scenes, MemoryMapGroups.ThemeMethod method, double resolution)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = MemoryMapGroups.Build(world.Claims, world.Bonds, world.Entities, new HashSet<Guid> { world.Owner }, Now, method, resolution);
        sw.Stop();
        var themes = Themes(result);
        var recovered = scenes.Count(s => themes.Any(t => t.Members.Count(m => s.Contains(m)) * 5 >= s.Length * 4));
        var glued = themes.Count(t => scenes.Count(s => t.Members.Count(m => s.Contains(m)) >= 3) >= 2);
        var shape = string.Join(";", themes.Select(th => string.Join("/", scenes.Select(sc => th.Members.Count(m => sc.Contains(m))))));
        ScaleReport.Line($"[THEMES] set={name} method={method} resolution={resolution} themes={themes.Count} recovered={recovered}/{scenes.Count} glued={glued} ms={sw.ElapsedMilliseconds} shape={shape}");
        return (themes.Count, recovered, scenes.Count, glued);
    }

    // Featured: at most twelve groups get a caption at once; the others are reached by the list and by search.
    [Fact]
    public void Twelve_groups_are_featured_and_the_rest_are_not()
    {
        var w = new World();
        for (var k = 0; k < 15; k++)
        {
            var people = Enumerable.Range(0, 4 + k % 3).Select(i => w.Add($"Pessoa {k}-{i}")).ToArray();
            foreach (var p in people) w.Link(w.Owner, p, $"TIPO{(char)('A' + k)}_DE");
        }
        var result = w.Run();
        Assert.Equal(15, result.Groups.Count(g => g.Kind == "bond"));
        Assert.Equal(12, result.Groups.Count(g => g.Featured));
        Assert.All(result.Groups, g => Assert.Equal(g.Featured, result.Groups.Where(x => x.Featured).Select(x => x.Key).Contains(g.Key)));
    }

    // 15) One claim with 3,000 participants: it makes no pairs, is a fact of each of them, and makes no entity group.
    [Fact]
    public void One_claim_with_three_thousand_participants_makes_no_pairs_or_entity_group()
    {
        var w = new World();
        var people = Enumerable.Range(0, 3000).Select(i => w.Add($"Pessoa {i:D4}")).ToArray();
        w.Claim(people.Prepend(w.Owner).ToArray());
        var result = w.Run();
        Assert.DoesNotContain(result.Groups, g => g.Kind == "entity");
        Assert.Equal(3000, Members(result, "t:PERSON").Count);
    }

    // Weight: an intended fact counts half, so ten of them are the five needed for an entity group and eight are not.
    [Theory]
    [InlineData(8, false)]
    [InlineData(10, true)]
    public void Intended_claims_count_half_towards_the_entity_threshold(int count, bool expected)
    {
        var w = new World();
        var person = w.Add("Dora Pires");
        for (var i = 0; i < 30; i++) w.Claim(w.Owner, w.Add($"Planta {i}", "plant"));
        for (var i = 0; i < count; i++) w.ClaimWeighted(0.5, w.Owner, person);
        var result = w.Run();
        Assert.Equal(expected, result.Groups.Any(g => g.Kind == "entity" && g.EntityId == person));
    }

    // Scale measurements (synthetic, invented). Printed, not asserted, except that every run finishes with valid groups.
    [Theory]
    [InlineData(1_000, 300)]
    [InlineData(10_000, 3_000)]
    [InlineData(30_000, 3_000)]
    public void Scale_of_the_pure_builder_is_measured(int claimCount, int entityCount)
    {
        var random = new Random(11);
        var w = new World();
        var ids = Enumerable.Range(0, entityCount).Select(i => w.Add($"Entidade {i:D4}", i % 3 == 0 ? "person" : "thing")).ToArray();
        // Structure: a hub-like set of 30 people with many episodes, plus random noise.
        var hubs = ids.Take(30).ToArray();
        for (var i = 0; i < claimCount; i++)
        {
            var people = i % 4 == 0
                ? new[] { w.Owner, hubs[random.Next(hubs.Length)], ids[random.Next(ids.Length)] }
                : new[] { ids[random.Next(ids.Length)], ids[random.Next(ids.Length)] };
            w.ClaimOn(Now.AddMinutes(-i * 7), people);
        }
        var sw = Stopwatch.StartNew();
        var result = w.Run();
        sw.Stop();
        var json = JsonSerializer.Serialize(result.Groups);
        ScaleReport.Line($"[MEMGROUPS-SCALE] builder claims={claimCount} entities={entityCount} ms={sw.ElapsedMilliseconds} groups={result.Groups.Count} groupsJsonBytes={json.Length}");
        Assert.True(result.Groups.Count(g => g.Kind == "entity") <= 8);
        Assert.True(result.Groups.Count(g => g.Kind == "type") <= 6);
        // Not a target: a bound that catches a return of the quadratic work (it took 5 s at 30,000 before the work was cut).
        Assert.True(sw.ElapsedMilliseconds < 30_000);
    }

    [Fact]
    public void Theme_that_splits_never_gives_the_same_key_to_two_groups()
    {
        var w = new World();
        string[] types = ["person", "organization", "event"];
        var all = Enumerable.Range(0, 10).Select(i => w.Add("Nome " + i, types[i % 3])).ToArray();
        var random = new Random(7);
        var old = Now.AddDays(-60);
        for (var i = 0; i < 40; i++) w.ClaimOn(old.AddDays(-i), all.OrderBy(_ => random.Next()).Take(3).ToArray());
        Assert.Single(Themes(MemoryMapGroups.Build(w.Claims, w.Bonds, w.Entities, new HashSet<Guid> { w.Owner }, Now)));
        // This month the two halves live apart: each one keeps at least half of its members in the old theme.
        for (var i = 0; i < 400; i++)
            w.ClaimOn(Now.AddDays(-(i % 20) - 1), (i % 2 == 0 ? all[..5] : all[5..]).OrderBy(_ => random.Next()).Take(3).ToArray());

        var result = w.Run();

        Assert.Equal(2, Themes(result).Count);
        Assert.Equal(result.Groups.Count, result.Groups.Select(g => g.Key).Distinct().Count());
    }

    [Theory]
    [InlineData("Quais são meus jogos?", "JOGO")]
    [InlineData("Quais são os meus projetos?", "PROJET")]
    public void Question_words_never_become_search_terms(string question, string only) =>
        Assert.Equal([only], MemoryQueryTerms.Stems(question));
}
