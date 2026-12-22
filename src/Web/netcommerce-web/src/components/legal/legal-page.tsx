import { Fragment } from 'react';

import { getI18n } from '@/lib/i18n/server';
import type { Messages } from '@/lib/i18n';
import { shopDetails } from '@/lib/shop/details';

/** A legal page: heading, sections, and who the seller is. The texts live in lib/i18n/messages. */
export async function LegalPage({ page }: { page: Exclude<keyof Messages['legal'], 'contact'> }) {
  const { t } = await getI18n();
  const shop = shopDetails();
  const { title, sections } = t.legal[page];

  return (
    <main id="main" className="stack rail prose">
      <h1 className="heading-major">{title}</h1>
      {sections(shop).map((section) => (
        <Fragment key={section.heading}>
          <h2>{section.heading}</h2>
          {section.body?.map((paragraph) => <p key={paragraph}>{paragraph}</p>)}
          {section.steps ? (
            <ol>
              {section.steps.map((step) => (
                <li key={step}>{step}</li>
              ))}
            </ol>
          ) : null}
          {section.link ? (
            <p>
              <a href={section.link.href}>{section.link.text}</a>
            </p>
          ) : null}
        </Fragment>
      ))}
      <h2>{t.legal.contact}</h2>
      <address>
        {shop.legalName}
        <br />
        {shop.address}
        <br />
        {shop.email}
        <br />
        {shop.phone}
      </address>
    </main>
  );
}
