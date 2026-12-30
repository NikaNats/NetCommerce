import { Fragment } from 'react';

import { getLegalTexts } from '@/lib/i18n/legal.server';
import { getI18n } from '@/lib/i18n/server';
import type { Messages } from '@/lib/i18n';
import { countryNamer } from '@/lib/orders/countries';
import { shopDetails } from '@/lib/shop/details';
import { getShop } from '@/lib/shop/shop.server';

/** A legal page: heading, sections, and who the seller is. The texts live in lib/i18n/messages. */
export async function LegalPage({ page }: { page: 'terms' | 'returns' | 'privacy' }) {
  const { locale, t } = await getI18n();
  const legal = await getLegalTexts();
  const { title, sections } = legal[page];
  const settings = await getShop();

  if (!settings) {
    return (
      <main id="main" className="container-page container-text page prose">
        <h1>{title}</h1>
        <p className="notice" role="alert">
          {t.home.unavailable}
        </p>
      </main>
    );
  }

  const shop = shopDetails(settings, countryNamer(locale));
  return (
    <main id="main" className="container-page container-text page prose">
      <h1 className="text-fg">{title}</h1>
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
          {section.form ? (
            <ul className="blank-form">
              {section.form.map((field) => (
                <li key={field}>{field}</li>
              ))}
            </ul>
          ) : null}
          {section.link ? (
            <p>
              <a href={section.link.href}>{section.link.text}</a>
            </p>
          ) : null}
        </Fragment>
      ))}
      <h2>{legal.contact}</h2>
      <address>
        {shop.legalName}
        <br />
        {legal.identificationNumber} {shop.identificationNumber}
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
