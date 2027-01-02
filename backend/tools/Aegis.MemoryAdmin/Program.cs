// Copyright (C) 2026-2027 Pedro Hasson Castello. All rights reserved.

using Aegis.MemoryAdmin;

// Local administration only: no HTTP listener. Everything is a dry run unless --apply is given.
var connection = Environment.GetEnvironmentVariable("AEGIS_MEMORY_ADMIN_DATABASE") ?? "";
try
{
    return await AdminCommands.RunAsync(args, connection, TimeProvider.System, Console.Out, CancellationToken.None);
}
catch (AdminRefusedException error)
{
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (Exception error) when (error is InvalidOperationException or InvalidDataException or IOException or UnauthorizedAccessException)
{
    // Our own messages name no memory content; other failures print only their type, so no row text leaks.
    Console.Error.WriteLine(error.Message);
    return 1;
}
catch (Exception error)
{
    Console.Error.WriteLine("Memory administration failed: " + error.GetType().Name);
    return 1;
}
