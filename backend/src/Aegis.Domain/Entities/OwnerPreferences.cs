// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

namespace Aegis.Domain.Entities;

public sealed class OwnerPreferences
{
    public const int SingletonId = 1;
    public const int MaximumInstructionsLength = 2000;

    public int Id { get; private set; } = SingletonId;
    public string CustomInstructions { get; private set; } = "";
    public Guid Revision { get; private set; }
    public string? ChatModel { get; private set; }
    public string? ChatReasoningEffort { get; private set; }
    // Travel: whether a new e-mail about a saved booking may be read to update the trip (off until he agrees).
    public bool TripAutoRead { get; private set; }

    public void Update(string instructions)
    {
        if (instructions.Length > MaximumInstructionsLength || instructions.Contains('\0'))
            throw new ArgumentException("Informe instruções válidas de até 2.000 caracteres.");
        CustomInstructions = instructions.Trim();
        Revision = Guid.NewGuid();
    }

    public void UpdateChat(string model, string reasoningEffort)
    {
        ChatModel = model;
        ChatReasoningEffort = reasoningEffort;
        Revision = Guid.NewGuid();
    }
}
