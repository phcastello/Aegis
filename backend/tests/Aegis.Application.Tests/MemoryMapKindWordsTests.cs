// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.
using System.Text.RegularExpressions;
using Aegis.Application.Memory;
using Xunit;
namespace Aegis.Application.Tests;
// The words that make two kinds the same kind live twice: KIND_WORDS in the client and KindFamilies in the server.
// This test reads the client file and fails when they differ, so the map and its groups never disagree.
public sealed class MemoryMapKindWordsTests
{
    private static string ClientFile()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var path = Path.Combine(dir.FullName, "packages", "aegis-client", "src", "services", "memoryMapLabels.ts");
            if (File.Exists(path)) return path;
        }
        throw new FileNotFoundException("memoryMapLabels.ts of the client was not found above the test output.");
    }

    private static Dictionary<string, string[]> ClientWords()
    {
        var text = File.ReadAllText(ClientFile());
        var start = text.IndexOf("const KIND_WORDS", StringComparison.Ordinal);
        var block = text[start..text.IndexOf("};", start, StringComparison.Ordinal)];
        var families = new Dictionary<string, string[]>();
        foreach (Match line in Regex.Matches(block, @"^\s+(\w+): \[(.*)\],?$", RegexOptions.Multiline))
            families[line.Groups[1].Value] = Regex.Matches(line.Groups[2].Value, "'([a-z]+)'").Select(m => m.Groups[1].Value).ToArray();
        return families;
    }

    [Fact]
    public void The_server_and_the_client_have_the_same_kind_words_in_the_same_families()
    {
        var client = ClientWords();
        Assert.NotEmpty(client);
        Assert.Equal(client.Keys.Order(), MemoryMapGroups.KindFamilies.Keys.Order());
        foreach (var (family, words) in client)
            Assert.Equal(words.Order(), MemoryMapGroups.KindFamilies[family].Order());
    }

    // Every client word, written in any case, with accents, spaces or underscores, falls in the group of its family.
    [Fact]
    public void Every_client_word_gives_the_group_key_of_its_family_however_it_is_written()
    {
        foreach (var (family, words) in ClientWords())
        {
            var key = MemoryMapGroups.KindGroupKeys[family];
            foreach (var word in words)
            {
                Assert.Equal(key, MemoryMapGroups.TypeKey(word));
                Assert.Equal(key, MemoryMapGroups.TypeKey(word.ToUpperInvariant()));
                Assert.Equal(key, MemoryMapGroups.TypeKey($" {word.ToUpperInvariant()}_ "));
            }
        }
        Assert.Equal("THING", MemoryMapGroups.TypeKey("VIDEO_GAME"));
        Assert.Equal("PLACE", MemoryMapGroups.TypeKey("Lugár"));
        Assert.Equal("GARDEN_PLANT", MemoryMapGroups.TypeKey("garden plant"));
    }
}
