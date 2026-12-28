# C# Networking: TCP Group Chat

[![Build & Test](https://github.com/miguelrg14/VS_CSharp-Networking/actions/workflows/dotnet.yml/badge.svg)](https://github.com/miguelrg14/VS_CSharp-Networking/actions/workflows/dotnet.yml)

Coursework from the Networks and Communications subject of my Computer Science & Video Game Engineering degree
at ESNE, refactored into a single .NET 10 solution: a multi-client **TCP group chat** (server and client) whose
history is stored in a **SQLite** database, plus the exercises that led to it: threads, a raw-socket echo server
and shared state protected with locks.
Everything is covered by unit and end-to-end tests that run on every push.

Part 3 of my university C# work. Also see
[VS_CSharp-Fundamentals](https://github.com/miguelrg14/VS_CSharp-Fundamentals) (console and data structures) and
[VS_CSharp-WinForms-Games](https://github.com/miguelrg14/VS_CSharp-WinForms-Games) (OOP and Windows Forms).

## The chat

![The server and two clients: ana and ben chat, ben's first nickname is taken, then /who, /search and /stats](docs/chat-demo.gif)

*The server log on top, two clients below. The nickname `ana` is already taken, so the second client picks `ben`;
then they chat and try `/who`, `/search` and `/stats`.*

- **Many clients at once**: each connection is served by its own asynchronous task, up to 200 by default.
- **Nicknames** are validated and unique (case-insensitive); a taken one is rejected and the client can try again.
- **History in SQLite**: every message is saved in `chat-history.db`, so the conversation survives server restarts.
  New members receive the last messages, like opening a group in a messaging app; `/history` shows them again.
- **Search and statistics** run as SQL queries: `/search <text>` finds old messages and `/stats` lists the most
  active users (`GROUP BY` + `COUNT`).
- **Commands**: `/who` (who is online), `/history`, `/search <text>`, `/stats`, `/help`, `/quit`. Joins and departures
  are announced to everyone.
- **Robust**: abrupt disconnections are detected and announced, and one broken connection never stops a broadcast.

### Added after the course

The parts below, the load test and the last two demos of *Networking basics* were added later. They are not part of
the coursework.

- **Backpressure**: each client has a bounded outgoing queue (`System.Threading.Channels`, 512 lines) with its own
  writer task. A client that stops reading fills its queue and is disconnected; the others never wait for it.
- **Bounded line length**: a line longer than 4096 bytes is refused while it is being read, and that connection is closed.
- **Heartbeat**: after 30 s of silence the server sends a PING, which `ChatClient` answers by itself. Another 30 s of
  silence disconnects, so half-open connections do not stay in the chat. Choosing a nickname has a 60 s limit.
- **Rate limiting**: a token bucket per member (bursts of 10, then 2 messages per second). Extra messages are refused
  with a notice, without disconnecting.
- **Connection limit**: over the maximum, the client is told the server is full.
- **TLS (optional)**: `--cert` on the server, `--tls` or `--trust` on the client.
- **Graceful shutdown**: Ctrl+C tells the clients "Server is shutting down." and flushes their queues (2 s limit).

For a visual version of these ideas, made in Unity, see [U_Networking-Notes](https://github.com/miguelrg14/U_Networking-Notes).

## Projects

| Project | Type | What it shows |
| --- | --- | --- |
| [`src/Chat.Core`](src/Chat.Core) | Class library | The protocol, the thread-safe chat room and history, the async `TcpListener` server and the client |
| [`src/Chat.Storage.Sqlite`](src/Chat.Storage.Sqlite) | Class library | `SqliteMessageStore`: schema creation and versioning, parameterized queries, search and statistics with Microsoft.Data.Sqlite |
| [`src/Chat.Server`](src/Chat.Server) | Console app | Runs the server: `Chat.Server [port] [--db <file> \| --no-db] [--cert <file.pfx>]` (default port 12000, database `chat-history.db`), stops cleanly with Ctrl+C |
| [`src/Chat.Client`](src/Chat.Client) | Console app | Connects to it: `Chat.Client [host] [port] [--tls] [--trust <file.cer>]` (default localhost 12000) |
| [`src/Chat.LoadTest`](src/Chat.LoadTest) | Console app | `Chat.LoadTest [--host] [--port] [--clients 100] [--seconds 10] [--rate 1]`: connects real clients and reports deliveries and p50/p95/p99 latency; exit code 1 if any delivery is missing (default host 127.0.0.1) |
| [`src/NetworkingBasics`](src/NetworkingBasics) | Console app | The steps before the chat, in course order: threads running in parallel, one short-lived thread per name you type (stopped early with a `CancellationToken`), and an echo server written with the raw `Socket` API (`Bind`, `Listen`, `Accept`, `Receive`, `Send`). Added later: what happens on TCP without message framing, and UDP datagrams over loopback, one of them dropped on purpose by the demo |
| [`tests/*`](tests) | xUnit | Unit tests plus end-to-end tests that start a real server on a free port and connect real clients |

### Networking basics

The exercises that lead to the chat. Here three threads run at the same time, so their lines interleave:

![Three threads writing at different speeds, their lines interleaved](docs/threads-demo.gif)

## Download

Ready-to-run builds for Windows, Linux and macOS are on the
[Releases page](https://github.com/miguelrg14/VS_CSharp-Networking/releases/latest).
Extract the archive, start `Chat.Server`, then open `Chat.Client` in two or more terminals. To chat between computers
on the same network, run `Chat.Client <server-ip>` (the server's firewall must allow port 12000).
No .NET installation is needed. On macOS the apps are not signed: the first time, right-click the file and choose *Open*.

## Getting started

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download).

```bash
git clone https://github.com/miguelrg14/VS_CSharp-Networking.git
cd VS_CSharp-Networking

dotnet run --project src/Chat.Server          # terminal 1
dotnet run --project src/Chat.Client          # terminals 2, 3...
dotnet run --project src/NetworkingBasics     # the earlier exercises

dotnet test
```

In Visual Studio, open `Networking.sln`, then *Configure Startup Projects* → *Multiple startup projects* to start the
server and a client together.

## TLS

The server takes a PFX file and reads its password only from the environment variable `CHAT_CERT_PASSWORD`, never from
an argument. `--tls` validates the server's certificate as usual. For a self-signed certificate, `--trust` accepts
exactly the given certificate and no other; there is no option that turns validation off.

```bash
CHAT_CERT_PASSWORD=... dotnet run --project src/Chat.Server -- --cert server.pfx
dotnet run --project src/Chat.Client -- localhost 12000 --trust server.cer
```

## Load test

```bash
dotnet run -c Release --project src/Chat.Server     # terminal 1
dotnet run -c Release --project src/Chat.LoadTest   # terminal 2
```

One result, on one Windows PC, over loopback (Windows 10, Intel Core i7-10750H, 16 GB RAM, Release build), with 100
clients sending 1 message per second each for 10 s: 1000 messages sent, 99000 of 99000 deliveries received.

| History | p50 | p95 | p99 |
| --- | --- | --- | --- |
| Memory (`--no-db`) | 7.6 ms | 30.2 ms | 45.4 ms |
| SQLite (default) | 11.5 ms | 698.9 ms | 963.5 ms |

With SQLite each message is also committed to the database before it is delivered.

## Design notes

- **Message framing**: TCP is a byte stream, so one `Receive` can return half a message or two messages glued
  together. Every message is a line of UTF-8 text; a line reader always splits them correctly. The raw-socket echo
  server does the same by hand with a small buffer (`SocketLineReader`).
- **Thread safety**: the member list and the history are shared by every connection, so they are only touched under
  a lock. Messages are sent outside the lock. On the server, sending only queues the line, and one task per connection
  writes the queue, so two broadcasts never mix their bytes.
- **Control lines**: PING and PONG start with a control character that people do not type, so writing "PING" in the
  chat is a normal message. A client other than `ChatClient` must answer them or send something at least every minute.
- **Encoding**: UTF-8 on both sides, so accents and emoji arrive intact between Windows, Linux and macOS.
- **Storage behind an interface**: the server only knows `IMessageStore`. The in-memory and the SQLite stores pass
  the same contract tests, so either can be used (`--no-db` switches to memory).
- **Safe SQL**: every query uses parameters, never text glued into the SQL, so a message such as
  `'; DROP TABLE messages; --` is stored and searched as plain text. `LIKE` wildcards (`%`, `_`) are escaped, so
  searching "100%" finds that exact text.
- **Schema versioning**: the database records its schema version (`PRAGMA user_version`); the server creates the
  tables on first run and refuses a database made by a newer version instead of corrupting it.
- **Testable**: the chat room works with an `IChatMember` interface, so tests use fake members; the server accepts
  port 0, so tests run a real server on whatever port is free, and one test restarts it to check the history is kept.
  The limits are in one record (`ChatServerOptions`), so tests use short times. TLS tests create their certificate in
  memory, and the rate limiter is tested with a fake clock (`TimeProvider`).

## Continuous integration

- Every push and pull request builds the solution, runs the tests and does a short load test (20 clients, 3 s)
  against a real server.
- Pushing a version tag (`git tag v1.0.0 && git push origin v1.0.0`) publishes trimmed, self-contained executables
  for Windows, Linux and macOS to Releases, after checking that the published chat actually works and that the
  history survives a server restart.

## License

[MIT](LICENSE)
