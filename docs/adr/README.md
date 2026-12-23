# Decisions

Short records of the choices that shape the shop: what was chosen, why, and what it costs. Add one when a choice would be
expensive to reverse. Do not rewrite an old one; write a new one that replaces it.

| # | Decision |
|---|---|
| [1](0001-modular-monolith.md) | One application with separate modules |
| [2](0002-saga-and-outbox.md) | A saga leads each order, and messages are stored with the data |
| [3](0003-row-locks-for-stock.md) | PostgreSQL row locks protect the stock |
| [4](0004-tokens-stay-on-the-server.md) | The browser never gets a token |
| [5](0005-dotnet-11-without-native-aot.md) | .NET 11, with Native AOT switched off |
