import Link from 'next/link';
import type { AnchorHTMLAttributes } from 'react';

type Props = Omit<AnchorHTMLAttributes<HTMLAnchorElement>, 'href'>;

/** A plain link: signing in happens on another site, which Next's own navigation cannot open. */
export function SignInLink({ returnTo, ...link }: Props & { returnTo: string }) {
  return <a rel="nofollow" {...link} href={`/login?returnTo=${encodeURIComponent(returnTo)}`} />;
}

/** The account page, or sign-in on the way to it. */
export function AccountLink({ signedIn, ...link }: Props & { signedIn: boolean }) {
  return signedIn ? <Link {...link} href="/orders" /> : <SignInLink {...link} returnTo="/orders" />;
}
