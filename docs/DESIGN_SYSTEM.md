# Design System of the Storefront

How the web shop (`src/Web/netcommerce-web`) looks, and why. The look is quiet: warm grey, one black
button per view, thin lines, much space. The product is the only colourful thing on a page.

## Rules

- No countdowns, "only 2 left" pressure, popups, carousels that move by themselves, gradients or emoji.
- Never show data the shop does not have. There are no ratings, discounts or best sellers, because no API provides them.
- Colour is never the only sign of a state. A status has an icon and words.
- The spelling is formal and short, in Georgian and in English. All text is in `src/lib/i18n/messages`.

## Tokens

All tokens are in `src/app/globals.css`. Components use the Tailwind names (`bg-subtle`, `text-fg-2`,
`border-line-2`), never a hex value. The default colours of Tailwind are switched off.

| Group | Names | Use |
| --- | --- | --- |
| Surface | `bg`, `subtle`, `muted`, `hover`, `active`, `raised` | Page, footer, photo background, states, dialogs |
| Text | `fg`, `fg-2`, `fg-3` | Main, secondary, captions. All reach 4.5:1 |
| Line | `line`, `line-2`, `line-3`, `field` | Decoration. `field` is the border of a form control and reaches 3:1 |
| Action | `primary`, `primary-hover`, `on-primary` | The main button |
| State | `blue`, `green`, `red`, `orange`, each with `-bg` | Progress, success, error, low stock |
| Radius | `xs` 4, `sm` 6, `md` 8, `lg` 10, `xl` 12, `2xl` 16 px | |
| Motion | `--duration-*` 80 to 300 ms, `--ease-*` | Switched off by `prefers-reduced-motion` |

**Theme.** `data-theme` on `<html>` is `light`, `dark` or `system`, from the cookie `nc_theme`, so the
server renders the right one and nothing flashes. In CSS, use the `dark:` variant.

**Type.** Inter for Latin letters and digits, Noto Sans Georgian for Georgian, Geist Mono for order and
product codes. Styles: `text-hero`, `text-page`, `text-h2` to `text-h4`, `text-product`, `text-price`,
`text-lead`, `text-body`, `text-secondary`, `text-caption`, `text-badge`.

**Width.** `container-page`, together with `container-pdp`, `container-checkout`, `container-account`
or `container-text` for narrower pages.

## Components

| Component | File | Notes |
| --- | --- | --- |
| Button | `components/ui/button.tsx` | `button({ variant, size })` gives the classes, for `<button>` and links |
| Badge, StatusPill | `components/ui/badge.tsx`, `components/status-pill.tsx` | |
| Sheet | `components/ui/sheet.tsx` | Side or bottom panel. Traps the focus and gives it back |
| Toast | `components/ui/toast.tsx` | Announced politely. Inside an open sheet, show the message in the sheet instead |
| Quantity | `components/ui/quantity.tsx` | |
| EmptyState | `components/ui/empty-state.tsx` | Picture, one sentence, next step |
| ProductCard | `components/catalog/product-card.tsx` | One link; the heart and "add" are buttons on the photo, beside the link. With a mouse "add" appears on hover and focus, on a phone it is always there |
| ProductRow | `components/catalog/product-row.tsx` | Small photo, name, price. For the collection and the recently viewed |
| Search | `components/search/` | Opens with Ctrl/Cmd+K. Loaded on first use |
| Cart | `components/cart/` | `CartProvider` holds the state for the button, the drawer and the page |
| Illustrations | `components/illustrations.tsx` | Line drawings in the text colour, so they follow the theme |

### Decisions

- **The address holds the catalog state.** Filters, sorting and page are query parameters, so Back, reload and a shared link work, and filters work without JavaScript.
- **The cart of a visitor is a cookie** with ids, quantities and the price seen. The server reads names, prices and stock from the API every time. At sign-in the cart moves into the account.
- **A price to look at has no ".00"** (`price()`, "420 ₾"). A bill does (`money()`, "420,00 ₾"), so its columns line up: cart, checkout, orders, administration.
- **Photos of rooms carry the home page, and they are the photos of the categories.** The API gives each category one (`imageUrl`), set in the administration:
  - The first subcategory with a photo opens the page and the second one makes the collection. Top categories use theirs in their own tile, so no photo appears twice as long as two subcategories have one.
  - A category without a photo shows its first product. A shop without any has the drawing in the opening, as before.
  - Best is a wide photo (8:3, 2400 px) for the subcategory in the opening and a square or 4:5 one (1200 px) for the others, with the things in the middle, because every place crops it differently.
- **Five top categories make a mosaic**, any other number an even row.
- **One product fills the width of the window.** It is the only section that leaves the grid, so there is one loud moment per page.
- **No small label above a heading.** The breadcrumb and the photo already say where a product belongs.
- **Wishlist, comparison, recent products and searches stay in the browser.** The API has no place for them.
- **No animation, form, query or translation library.** CSS, Server Actions and the typed messages do that work here, and each library would cost JavaScript that the budget below does not have.

## Accessibility checklist (WCAG 2.2 AA)

Checked by machine on public and account pages, in both themes and on desktop and phone (`e2e/pages.spec.ts`, axe):
contrast, names, roles, landmarks, headings, and that no page scrolls sideways.

Check by hand when you change a component:

- [ ] Everything works with the keyboard alone, and the focus is always visible.
- [ ] A dialog takes the focus, closes with Escape and returns the focus.
- [ ] An error stands next to its field, is linked with `aria-describedby`, and the first wrong field gets the focus.
- [ ] A change without a page load is announced (`role="status"`).
- [ ] Controls are at least 24 px, and 44 px on touch (`touch`).
- [ ] Nothing sticky covers the focused element.
- [ ] The page works at 200 % zoom and at 320 px.

## Outside sources

The storefront was checked against the design rules that [ui-skills](https://github.com/ibelick/ui-skills) collects
(baseline-ui, better-ui, better-layout, better-typography, better-accessibility, better-writing, emil-design-eng and the
Vercel web interface guidelines). No code of theirs is used. Where they disagree with this document, this document wins:
Inter and Lucide stay, there are no entrance animations on scroll, no gradients and no serif headings.

From them: controls give way a little when pressed, photos have a faint edge, the browser bar follows the theme, an order
is cancelled in two steps, a focused field with an error keeps the colour of the error, and what has the focus is never
under the header or the bottom menu.

[Impeccable](https://github.com/pbakaus/impeccable) was used in the same way for the composition of the home, category and
product pages: the opening shows what the shop sells, no small labels above headings, no row of equal cards for the
promises, and a rhythm of quiet and loud sections. Its detector finds nothing in `src`. Run it with
`npx impeccable detect src/`.

## Performance budget

Measured on 31 December 2026 on the production build with the demo API, on one machine. "Phone" is Chrome
with a 4 times slower processor and a 1.6 Mbit/s network. The range covers the home page, the catalog and a product page.

| | Budget | Desktop | Phone |
| --- | --- | --- | --- |
| Largest contentful paint | 1.8 s | 0.1 to 0.5 s | 0.8 to 1.4 s |
| Layout shift | 0.05 | 0 | up to 0.01 |
| CSS, compressed | 50 KB | 15 KB | 15 KB |
| JavaScript, compressed | 150 KB | **184 to 205 KB** | **184 to 205 KB** |
| Lighthouse, mobile | 95 / 100 / 100 / 100 | | Performance 97 to 98 on the catalog and a product, **about 90** on the home page. Accessibility, best practices and SEO 100 |

- **JavaScript is over the budget.** React and Next.js alone take about 135 KB. The checkout loads more, for the card form.
- The home page score changes between runs, because Lighthouse sometimes estimates its largest paint at 3.5 s. In a real slowed-down load it is about 1 s.
- Any layout shift comes from the Georgian system font being replaced. It is smaller where the system font is Noto Sans Georgian.
- Interaction to next paint (budget 120 ms) needs real visitors and was not measured.

To keep it that way: import a dialog with `next/dynamic`, keep pages as Server Components, and keep long
texts out of `messages/ka.ts` and `messages/en.ts`, because every browser downloads both. The legal texts are separate for that reason.
