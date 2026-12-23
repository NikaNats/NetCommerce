# 4. The browser never gets a token

**Status:** accepted

**Context.** A token in the browser can be stolen by any script that gets onto the page.

**Decision.** The storefront server signs people in through Keycloak, keeps the tokens and calls the API for the browser.
The browser holds only a session cookie that scripts cannot read. Passwords are typed only at Keycloak. An admin also
needs a one-time code.

**Consequences.** Every call passes through the storefront server, so it must forward the visitor's address for the rate
limits to be fair. Redis has to be available for people to stay signed in.
