# 1. One application with separate modules

**Status:** accepted

**Context.** The shop has clearly different parts: catalog, orders, stock, payments. It is run by a very small team on one
server.

**Decision.** One API application. Each module has its own Domain, Application and Infrastructure projects and its own
database schema. Modules exchange messages and never reference each other. Architecture tests enforce this.

**Consequences.** One thing to deploy, watch and back up. All modules are released together, and one broken module can
affect the others. A module can be moved out later, because the others know only its messages.
