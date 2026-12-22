import { notFound, redirect } from 'next/navigation';
import type { Route } from 'next';

import { getSession, type ServerSession } from '@/lib/auth/server-session';
import { fetchSessionInfo, type SessionInfo } from '@/lib/api/client.server';

/**
 * Route guards for Server Components.
 *
 * ## Use these, not ad-hoc checks
 *
 * A page that forgets to check its session renders anyway and leaks its data
 * shape (or empty-state UI implying "no orders" to a signed-out visitor). These
 * helpers make "this route requires a session" a one-line, testable declaration.
 *
 * The API enforces authorization independently — `RequireAuthorization()` and
 * `RequireRateLimiting("PerUser")` on the endpoints, and the subject comes from
 * the validated token. These guards are for UX and defence in depth, never the
 * only thing between a user and someone else's data.
 *
 * ## Roles come from the BACKEND
 *
 * Role checks call the API's own /auth/session introspection. They never decode
 * a JWT locally: an unverified payload is attacker-controlled input, and using it
 * for an authorization decision would make the frontend the security boundary.
 */

function loginPath(returnTo: string): Route {
  return `/login?returnTo=${encodeURIComponent(returnTo)}` as Route;
}

/**
 * Require an authenticated session, or redirect to /login.
 *
 * `returnTo` is preserved so the user lands back where they intended instead of
 * at the homepage.
 */
export async function requireSession(returnTo = '/'): Promise<ServerSession> {
  const session = await getSession();

  if (!session) redirect(loginPath(returnTo));

  return session;
}

/**
 * Require a session the backend still accepts, and return who it belongs to.
 *
 * A session can outlive its tokens (signed out elsewhere, account disabled); then
 * the visitor signs in again instead of seeing an error page.
 */
export async function requireAccount(returnTo = '/'): Promise<SessionInfo> {
  await requireSession(returnTo);
  return (await fetchSessionInfo()) ?? redirect(loginPath(returnTo));
}

/**
 * Require one of the given roles, or answer with the ordinary 404 page, which does
 * not confirm that a restricted page exists here.
 */
export async function requireRole(
  returnTo = '/',
  allowed: string | readonly string[],
): Promise<void> {
  const info = await requireAccount(returnTo);
  const roles = [...info.realm_roles, ...info.client_roles];
  const permitted = typeof allowed === 'string' ? [allowed] : allowed;

  if (info.second_factor_missing && permitted.includes('admin'))
    redirect(`/second-factor?returnTo=${encodeURIComponent(returnTo)}` as Route);

  if (!roles.some((role) => permitted.includes(role))) notFound();
}

/** Shop administration pages and actions. The API checks the same role again. */
export function requireAdmin(returnTo = '/admin/orders'): Promise<void> {
  return requireRole(returnTo, 'admin');
}
