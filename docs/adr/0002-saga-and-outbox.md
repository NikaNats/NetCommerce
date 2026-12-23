# 2. A saga leads each order, and messages are stored with the data

**Status:** accepted

**Context.** An order touches stock, payment and delivery. Any step can fail, and the payment provider answers whenever it
wants. A crash between two steps must not lose an order or money.

**Decision.** `OrderFulfillmentSaga` keeps the state of each order and decides the next step. Wolverine saves outgoing
messages in the same database transaction as the data. All modules share one database, so no broker is needed.

**Consequences.** After a crash the work continues by itself. A message can arrive twice, so every handler must be safe to
repeat. A handler change needs `codegen write`. Orders that cannot be repaired automatically wait for a person and raise
an alert.
