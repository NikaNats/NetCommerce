# 3. PostgreSQL row locks protect the stock

**Status:** accepted

**Context.** Many customers can want the last unit at the same moment. Selling it twice is worse than making someone wait.

**Decision.** Every stock change first locks its rows with `SELECT … FOR UPDATE`, always in the same order, and reads the
stock in a second statement (`StockRowLocks`). There is no separate lock in Redis.

**Consequences.** The lock and the data cannot disagree, and it is released when the transaction ends or the server dies.
Orders for one product are handled one after another, which limits a single product to roughly 100–200 reservations a
second in our load tests. That is far more than this shop needs.
