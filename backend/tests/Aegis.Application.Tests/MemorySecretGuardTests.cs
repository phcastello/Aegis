// SPDX-License-Identifier: AGPL-3.0-only
// Copyright (C) 2026 Pedro Hasson Castello
// See ADDITIONAL_TERMS.md for the attribution term.

using Aegis.Application.Memory;
using Xunit;

namespace Aegis.Application.Tests;

public sealed class MemorySecretGuardTests
{
    [Theory]
    [InlineData("Minha senha: hunter2abc", "hunter2abc")]
    [InlineData("Minha senha do banco é hunter2abc.", "hunter2abc")]
    [InlineData("A senha do wifi da casa de praia é batata", "batata")]
    [InlineData("guarda aí: senha do servidor = cavalo bateria grampo", "cavalo bateria grampo")]
    [InlineData("a senha do roteador novo xk29fjw1", "xk29fjw1")]
    [InlineData("O PIN do cartão é 4821", "4821")]
    [InlineData("o token do serviço é abcdef", "abcdef")]
    [InlineData("código de segurança: 991", "991")]
    [InlineData("My password is sunflower", "sunflower")]
    [InlineData("usa ghp_abcdefghijklmnop123 no script", "ghp_abcdefghijklmnop123")]
    public void ACredentialIsRefusedAndItsValueIsRemoved(string text, string value)
    {
        Assert.True(MemorySecretGuard.ContainsSecret(text));
        Assert.DoesNotContain(value, MemorySecretGuard.Redact(text));
        Assert.Equal("memory_secret_not_allowed",
            Assert.Throws<MemoryException>(() => MemorySecretGuard.RejectIfSecret(text)).Code);
    }

    [Theory]
    [InlineData("Troquei a senha do banco ontem")]
    [InlineData("Esqueci minha senha de novo")]
    [InlineData("Prefiro gerenciador de senhas a anotar em papel")]
    [InlineData("Comprei um pin de metal para a mochila")]
    [InlineData("Minha irmã mora no apartamento 302 e trabalha com segurança")]
    public void TalkingAboutPasswordsWithoutOneIsNotASecret(string text)
    {
        Assert.False(MemorySecretGuard.ContainsSecret(text));
        Assert.Equal(text, MemorySecretGuard.Redact(text));
    }

    [Fact]
    public void TheRestOfTheMessageIsStillAvailable()
    {
        var clean = MemorySecretGuard.Redact("Minha senha do banco é Xy9!kk. Me mudei para o bairro Alto em maio.");
        Assert.DoesNotContain("Xy9!kk", clean);
        Assert.Contains("Me mudei para o bairro Alto em maio.", clean);
    }
}
