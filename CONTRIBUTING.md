# Contributing to BlueSoundPanel

Thank you for your interest in improving **BlueSoundPanel**!

## Prerequisites

- Windows 10 (19041+) or Windows 11 (recommended)
- [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)

## Local Development

```powershell
# Restore & build
dotnet build BlueSoundPanel.sln -c Release

# Run unit tests
dotnet test BlueSoundPanel.sln -c Release

# Run the tray flyout locally
dotnet run --project src/BlueSoundPanel/BlueSoundPanel.csproj
```

## Guidelines

- Keep `<AllowUnsafeBlocks>false</AllowUnsafeBlocks>` enabled—use managed interop marshaling with deterministic `try`/`finally` cleanup for COM and Win32 handles.
- Never commit personal Bluetooth MAC addresses, real device names from local hardware, or absolute local paths into tests or documentation. Use synthetic fixtures (e.g., `Studio Headphones`, `AA:BB:CC:DD:EE:01`).
- Keep pure logic (`EndpointMatcher`, `WatchdogStateMachine`) separated from OS APIs and covered by xUnit tests.
- Ensure `dotnet test` and `dotnet list package --vulnerable --include-transitive` pass cleanly before opening a pull request.
