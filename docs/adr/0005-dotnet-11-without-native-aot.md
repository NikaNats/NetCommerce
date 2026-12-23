# 5. .NET 11, with Native AOT switched off

**Status:** accepted, December 2026

**Context.** .NET 10 is the long-term support version. The code already runs on .NET 11, and the shop has not been launched.
Native AOT would start faster, but EF Core cannot build its models in an AOT binary without compiled models.

**Decision.** Stay on .NET 11 and run the normal runtime in production. Keep the code ready for AOT: generated JSON,
generated handlers, and the analyzers on.

**Consequences.** The shop must move to .NET 12 before support for .NET 11 ends. A new
response type must be added to `ApiJsonContext`.
