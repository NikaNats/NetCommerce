import { SignJWT } from 'jose';

import { ApiError, apiFetch } from '@/lib/api/client.server';
import { getSession } from '@/lib/auth/server-session';
import { readConfig } from '@/lib/config';

/**
 * BFF hub-token mint for the authenticated realtime hub.
 *
 * The browser must authenticate to the API's SignalR hub, but it deliberately
 * never holds a Keycloak bearer token (those stay in the server-side session).
 * So this route — same-origin, session-cookie authenticated — resolves the user
 * via the API's authenticated /auth/session endpoint and mints a short-lived
 * HS256 hub JWT (5 minutes, scope aud=netcommerce-realtime) that the SignalR
 * client presents via accessTokenFactory.
 *
 * Security posture vs the previous WolverineHub mapping:
 * - Anonymous callers get 401 (no session → no token, ever).
 * - The token cannot call the API: its audience/issuer differ from Keycloak
 *   tokens and the API only accepts it on the hub endpoint (RealtimeHub scheme).
 * - Delivery is scoped server-side to the token subject's group, so a token for
 *   user A can never receive user B's order notifications.
 */

interface SessionInfo {
  user_id: string;
}

const HUB_TOKEN_TTL_SECONDS = 300;

export async function GET(): Promise<Response> {
  if (!(await getSession())) {
    return Response.json({ error: 'Sign in to connect realtime updates.' }, { status: 401 });
  }

  try {
    const session = await apiFetch<SessionInfo>('/api/v1/auth/session', { method: 'GET' });
    if (!session.user_id) {
      return Response.json({ error: 'Could not resolve the signed-in user.' }, { status: 401 });
    }

    const signingKey = new TextEncoder().encode(readConfig().realtimeHubSigningKey);
    const token = await new SignJWT({})
      .setProtectedHeader({ alg: 'HS256' })
      .setSubject(session.user_id)
      .setIssuer('netcommerce-bff')
      .setAudience('netcommerce-realtime')
      .setIssuedAt()
      .setExpirationTime(`${HUB_TOKEN_TTL_SECONDS}s`)
      .sign(signingKey);

    return Response.json(
      { token, expiresIn: HUB_TOKEN_TTL_SECONDS },
      { headers: { 'Cache-Control': 'no-store' } },
    );
  } catch (cause) {
    if (cause instanceof ApiError) {
      return Response.json(
        { error: cause.message, correlationId: cause.correlationId },
        { status: cause.status },
      );
    }

    console.error('[realtime/hub-token] unexpected failure', cause);
    return Response.json({ error: 'Could not issue a realtime token.' }, { status: 502 });
  }
}
