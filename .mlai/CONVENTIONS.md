# Conventions

## Project scope
- This repo is ONLY a cross-platform LAN messenger (C# / .NET 10, ASP.NET Core SignalR,
  Kestrel, UDP discovery, Avalonia UI, EF Core + SQLite, xUnit).
- It has nothing to do with web3, blockchain, smart contracts, crypto or frontend web.
  Treat every task as .NET backend/desktop work.
- Do not do web research for tasks that can be answered from the repo
  (git, build, test, code changes).

## Guards (added after a mistake repeated)
- Before finishing, stop the servers and background commands you started; long-lived work goes in a job or the preview.
- Report a test, build or fix as passing only after running it in the same task; quote the command and its result.
