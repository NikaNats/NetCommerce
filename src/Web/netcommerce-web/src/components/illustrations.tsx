import type { ReactNode } from 'react';

/**
 * The shop's own drawings: one black line, a few black shapes, slightly uneven like a hand
 * drawing. They only accompany text, so screen readers skip them. Colours follow the theme.
 */
function Drawing({ viewBox = '0 0 240 200', children }: { viewBox?: string; children: ReactNode }) {
  return (
    <svg
      viewBox={viewBox}
      fill="none"
      stroke="currentColor"
      strokeWidth="2.6"
      strokeLinecap="round"
      strokeLinejoin="round"
      aria-hidden="true"
      className="block h-auto w-full text-fg"
    >
      {children}
    </svg>
  );
}

const PAPER = 'var(--bg)';
const INK = 'currentColor';

const HAIR = {
  short: 'M-19 2C-25-17-11-29 4-27 19-26 25-11 18 3 17-3 15-8 10-11 1-7-9-8-14-9-17-6-18-2-19 2Z',
  bun: 'M-19 3C-26-14-14-26-3-26-8-36 8-42 12-32 13-29 11-26 9-25 22-21 23-7 18 4 17-3 14-9 8-13 1-7-8-6-14-8-18-5-18-1-19 3Z',
  long: 'M-20 26C-25 8-27-29 3-27 28-25 22 6 23 27 19 27 16 24 16 20L16-4C10-6 6-10 4-14-2-8-9-6-14-6-17 3-14 18-13 25-15 27-18 27-20 26Z',
};

function Head({ x, y, hair, turn = 0 }: { x: number; y: number; hair: keyof typeof HAIR; turn?: number }) {
  return (
    <g transform={`translate(${x} ${y}) rotate(${turn})`}>
      <path d="M-16-7C-18 9-11 21 1 21 13 21 18 9 16-7" fill={PAPER} />
      <path d={HAIR[hair]} fill={INK} strokeWidth="1.5" />
      <path d="M2 3l3 7-4 .5M-3 14.5c3 2.5 6 2.5 9 .3" strokeWidth="2" />
      <circle cx="-5" cy="3" r="1.7" fill={INK} stroke="none" />
      <circle cx="10" cy="3" r="1.7" fill={INK} stroke="none" />
    </g>
  );
}

const Ground = ({ d = 'M18 183c40-3 60 2 96 0s72-2 108 1' }: { d?: string }) => <path d={d} />;

export function EmptyCartDrawing() {
  return (
    <Drawing>
      <Ground />
      {/* legs, shoes */}
      <path d="M60 122c-2 20-4 38-5 56M82 122c3 19 6 37 7 56" />
      <path d="M46 182c0-5 5-6 11-5l1 5ZM82 182c0-5 5-6 12-5l6 5Z" fill={INK} />
      <path d="M56 118c8 3 20 3 30 0l4 34c-12 4-26 4-37 0Z" fill={PAPER} />
      {/* jumper */}
      <path d="M57 74c-7 14-6 34-5 48 11 4 24 4 36 0 0-16 0-34-6-47-8-5-18-5-25-1Z" fill={INK} />
      <Head x={71} y={48} hair="bun" turn={8} />
      {/* arm to the handle */}
      <path d="M80 82c10 8 18 13 31 15" strokeWidth="11" />
      <path d="M111 97l8-1" strokeWidth="5" />
      {/* trolley */}
      <path d="M114 90c5 0 9 1 11 6l15 50c1 5 4 7 9 7h50" />
      <path d="M128 104c28-2 58-2 86 0l-11 36c-21 2-42 3-64 3" fill={PAPER} />
      <path d="M148 104l6 38M171 103l1 39M194 104l-6 37M133 117c25-1 51-2 76 0M137 130c22-1 45-1 68-1" strokeWidth="1.8" />
      <circle cx="153" cy="169" r="8" fill={PAPER} />
      <circle cx="194" cy="169" r="8" fill={PAPER} />
      <circle cx="153" cy="169" r="1.6" fill={INK} />
      <circle cx="194" cy="169" r="1.6" fill={INK} />
      {/* a moth: nothing else is inside */}
      <path d="M176 74c-8-10-17-6-13 1 2 4 8 4 13-1Zm0 0c4-12 14-11 13-3-1 5-7 7-13 3Z" fill={PAPER} />
      <path d="M176 74l3 9M170 92c-4 1-5-4-2-5" strokeWidth="1.8" />
    </Drawing>
  );
}

export function EmptyWishlistDrawing() {
  return (
    <Drawing>
      <Ground />
      <path d="M100 126c-3 18-9 32-14 52M122 126c4 19 8 34 14 52" />
      <path d="M76 182c0-5 5-6 11-5l2 5ZM131 182c0-5 4-6 11-5l7 5Z" fill={INK} />
      <path d="M92 118l39 0 6 40c-17 5-35 5-50 0Z" fill={PAPER} />
      <path d="M95 80c-6 14-5 28-4 42 13 4 27 4 41 0 1-15 0-29-6-42-9-5-22-5-31 0Z" fill={PAPER} />
      <path d="M93 92c13 3 26 3 37 0M91 104c14 3 28 3 41 0M91 115c14 3 28 3 41 0" strokeWidth="1.8" />
      <Head x={110} y={52} hair="long" turn={-4} />
      <path d="M96 86c-14 4-24 0-33-9M126 86c14 3 23-3 31-13" strokeWidth="9" />
      <path d="M96 86c-14 4-24 0-33-9M126 86c14 3 23-3 31-13" strokeWidth="4.5" stroke={PAPER} />
      {/* the heart is still only an outline */}
      <path d="M172 72c-14-12-26-20-22-33 4-11 18-10 22 1 5-11 20-12 23 0 3 13-10 22-23 32Z" fill={PAPER} strokeDasharray="7 6" />
      <path d="M48 66c-7-6-13-10-11-17 2-5 9-5 11 1 3-6 10-6 12 0 1 7-5 11-12 16Z" fill={INK} />
      <path d="M186 104l5 5M196 96l8 2M30 96l-6 4" strokeWidth="1.8" />
    </Drawing>
  );
}

export function NoResultsDrawing() {
  return (
    <Drawing>
      <Ground />
      <path d="M66 126c-4 18-6 34-8 52M90 126c3 18 8 34 12 52" />
      <path d="M48 182c0-5 5-6 12-5l1 5ZM97 182c0-5 5-6 11-5l7 5Z" fill={INK} />
      {/* long coat */}
      <path d="M62 78c-10 20-12 46-14 72 18 7 42 7 60 0-3-28-6-52-17-72-9-5-21-5-29 0Z" fill={INK} />
      <path d="M78 84l1 66" stroke={PAPER} strokeWidth="1.8" />
      <circle cx="84" cy="102" r="1.7" fill={PAPER} stroke="none" />
      <circle cx="84" cy="118" r="1.7" fill={PAPER} stroke="none" />
      <Head x={78} y={52} hair="short" turn={9} />
      <path d="M92 88c14 10 26 11 41 4" strokeWidth="10" />
      <path d="M133 92l8-5" strokeWidth="5" />
      {/* magnifier */}
      <path d="M138 96l17-20" strokeWidth="6" />
      <circle cx="174" cy="54" r="29" fill={PAPER} />
      <path d="M157 48c3-8 9-12 17-13" strokeWidth="1.8" />
      <path d="M166 60l16-1M171 50l.1 0M182 49l.1 0" />
      {/* what is being looked for */}
      <path d="M190 178c2-10 14-13 20-6 6-3 11 1 10 7M200 162l-3-6M210 162l4-6" strokeWidth="1.8" />
      <path d="M136 170l8-3M150 164l8-3M164 158l7-2" strokeWidth="1.8" strokeDasharray="2 5" />
    </Drawing>
  );
}

export function ParcelDrawing() {
  return (
    <Drawing>
      <Ground />
      <path d="M106 134c-6 14-12 28-22 44M130 134c10 12 20 22 24 40" />
      <path d="M74 180c1-5 6-6 12-3l0 6ZM148 179c1-5 6-6 11-5l5 7Z" fill={INK} />
      <path d="M100 126l36 0 3 22c-14 5-28 5-41 0Z" fill={INK} />
      <path d="M101 88c-6 13-5 28-3 42 13 4 27 4 40 0 2-14 1-29-5-42-10-5-23-5-32 0Z" fill={PAPER} />
      <path d="M99 104c13 3 27 3 39 0M98 116c13 3 27 3 40 0" strokeWidth="1.8" />
      <Head x={117} y={62} hair="short" turn={-5} />
      {/* arms up, holding the box */}
      <path d="M102 94C88 84 80 66 82 42M133 94c15-9 23-27 21-52" strokeWidth="9.5" />
      <path d="M102 94C88 84 80 66 82 42M133 94c15-9 23-27 21-52" strokeWidth="4.6" stroke={PAPER} />
      <path d="M72 6c30-2 62-2 92 0 1 11 0 23-1 33-30 2-60 2-90 0-2-11-2-22-1-33Z" fill={PAPER} />
      <path d="M109 5l1 35M127 5l0 35" strokeWidth="1.8" />
      <path d="M109 5h18v35h-18Z" fill={INK} stroke="none" />
      <path d="M52 30l-9-4M50 46l-9 2M184 28l9-5M186 46l9 2M178 12l6-7M60 12l-6-7" strokeWidth="1.8" />
    </Drawing>
  );
}

export function LostParcelDrawing() {
  return (
    <Drawing>
      <Ground />
      {/* an island with a sign */}
      <path d="M62 182c2-26 0-60-1-92" strokeWidth="5" />
      <path d="M30 66c22-2 42-2 62 0l12 12-11 12c-21 2-42 2-63 0Z" fill={PAPER} />
      <path d="M44 78h.1M54 78h.1M64 78h.1" strokeWidth="4" />
      <path d="M26 100c16-2 32-2 48-1v20c-16 2-32 2-48 0l-10-10Z" fill={INK} />
      {/* the parcel walks */}
      <path d="M136 156c-2 8-4 14-9 22M168 156c4 8 8 13 15 19" />
      <path d="M116 181c1-5 6-6 11-4l2 5ZM180 180c1-5 5-6 10-4l4 6Z" fill={INK} />
      <path d="M116 96c23-3 46-3 69 0 2 20 2 40-1 60-22 3-44 3-66 0-3-20-4-40-2-60Z" fill={PAPER} />
      <path d="M143 95l1 24 7-5 7 5 0-24Z" fill={INK} />
      <circle cx="136" cy="130" r="2" fill={INK} stroke="none" />
      <circle cx="162" cy="130" r="2" fill={INK} stroke="none" />
      <path d="M144 142c4-3 8-3 12 0" strokeWidth="2" />
      <path d="M117 126c-9 4-14 2-18-5M184 126c9-2 14-9 15-19" />
      <path d="M194 78c0-11 17-11 16 0-1 7-8 6-8 14M202 101h.1" strokeWidth="3.4" />
    </Drawing>
  );
}

export function CourierDrawing() {
  return (
    <Drawing>
      <Ground />
      <circle cx="66" cy="152" r="28" fill={PAPER} />
      <circle cx="176" cy="152" r="28" fill={PAPER} />
      <path d="M66 126v52M41 152h50M48 134l36 36M176 126v52M151 152h50M158 134l36 36" strokeWidth="1" />
      <path d="M66 152l26-46h62l-34 46ZM92 106l28 46M176 152l-24-58M152 94c6-3 12-3 18 0" />
      <path d="M82 98c7-2 14-2 21 0" strokeWidth="6" />
      {/* box on the back */}
      <path d="M36 74c14-1 28-1 41 0 1 13 0 25-1 36-13 1-26 1-39 0-2-12-2-24-1-36Z" fill={PAPER} />
      <path d="M52 73v38h9V73Z" fill={INK} />
      {/* rider */}
      <path d="M96 98c14 4 25 12 28 24 1 9-2 18-3 27" strokeWidth="10" />
      <path d="M116 153c4-3 10-2 14 1l-2 5h-13Z" fill={INK} />
      <path d="M88 98c4-20 14-34 32-40 8 2 12 8 10 14-8 8-14 18-18 30-8 3-17 2-24-4Z" fill={INK} />
      <path d="M124 72c8 12 16 18 30 21" strokeWidth="8.5" />
      <path d="M124 72c8 12 16 18 30 21" strokeWidth="3.8" stroke={PAPER} />
      <Head x={132} y={38} hair="short" turn={6} />
      <path d="M112 30c2-18 34-24 42-2 4 1 8 3 11 6-16 2-34 1-53-4Z" fill={PAPER} />
      <path d="M22 96H8M24 112H12M20 128h-8" strokeWidth="1.8" />
    </Drawing>
  );
}

export function OpenBoxDrawing() {
  return (
    <Drawing>
      <Ground />
      <path d="M62 104c38-3 78-3 116 0 2 26 1 52-1 76-38 3-76 3-113 0-3-25-4-50-2-76Z" fill={PAPER} />
      <path d="M62 104L36 82c26-3 50-3 74-1l12 21M178 104l28-20c-25-4-49-5-72-3l-12 21" fill={PAPER} />
      <path d="M62 104l-22 18c22 3 44 3 66 1l16-20M178 104l20 17c-20 3-41 4-62 2l-14-20" fill={PAPER} />
      <path d="M150 150c9-1 18-1 26 0v18c-9 1-17 1-26 0Z" fill={INK} />
      {/* back it goes */}
      <path d="M96 58c-4-26 34-40 50-18 5 8 5 18 0 26M82 48l14 12 11-14" strokeWidth="3.4" />
      <path d="M120 74l0 10M108 76l-3 8M133 76l4 8" strokeWidth="1.8" />
    </Drawing>
  );
}

/** The quiet corner on the home page. */
export function StillLifeDrawing() {
  return (
    <Drawing viewBox="0 0 560 420">
      <path d="M20 392c120-5 220 3 330 0 70-2 130-2 190 1" />
      {/* window */}
      <path d="M58 46c40-3 80-3 118 0 3 52 3 104 0 154-40 3-79 3-118 0-3-50-3-102 0-154Z" />
      <path d="M117 45l1 157M57 122c40-2 80-2 120 0" strokeWidth="2" />
      <path d="M76 100c4-18 26-20 30-6 12-2 14 12 4 13H78c-6 0-7-5-2-7Z" fill={PAPER} strokeWidth="2" />
      <circle cx="152" cy="76" r="10" fill={INK} />
      {/* shelf */}
      <path d="M226 118c46-2 92-2 138 0v8c-46 2-92 2-138 0ZM244 127l0 14M346 127l0 14" fill={PAPER} />
      <path d="M240 68h15v49h-15ZM274 62h12v55h-12Z" fill={INK} />
      <path d="M257 74h15v43h-15ZM288 78l13-4 11 41-13 3Z" fill={PAPER} />
      <path d="M326 117c-9-8-7-26 4-30v-8h10v8c11 5 13 22 4 30Z" fill={PAPER} />
      <path d="M335 79c-2-14-9-18-12-28M335 79c1-15 8-20 10-34M328 62l-10-2M341 60l9-6" strokeWidth="2" />
      {/* floor lamp */}
      <path d="M494 390c2-90 2-190-2-286M464 391c18-4 42-4 60 0" />
      <path d="M468 44c16-3 32-3 48 0l18 60c-28 4-56 4-84 0Z" fill={PAPER} />
      <path d="M506 104l0 24" strokeWidth="2" />
      <circle cx="506" cy="132" r="3" fill={INK} />
      {/* armchair */}
      <path d="M306 222c30-10 86-10 114 0 10 22 10 56 6 86-42 8-84 8-124 0-6-30-6-64 4-86Z" fill={INK} />
      <path d="M284 268c-2-16 22-18 26-2l4 40c32 5 66 5 98 0l5-40c5-16 28-13 26 3l-8 86c-46 6-96 6-142 0Z" fill={PAPER} />
      <path d="M314 306c-4 14-2 26-2 48M412 306c4 14 2 28 0 48M312 326c34 6 68 6 100 0" strokeWidth="2" />
      <path d="M302 358l-6 32M424 358l7 32" strokeWidth="6" />
      {/* reader */}
      <path d="M336 330c-14 4-40 8-50 14-4 14-4 26-4 37M360 332c-10 12-30 18-48 22-4 8-6 18-8 27" strokeWidth="17" />
      <path d="M336 330c-14 4-40 8-50 14-4 14-4 26-4 37M360 332c-10 12-30 18-48 22-4 8-6 18-8 27" strokeWidth="11.5" stroke={PAPER} />
      <path d="M264 392c2-9 10-10 24-7l2 7ZM286 392c2-9 10-10 24-7l2 7Z" fill={INK} />
      <path d="M334 238c-10 26-12 60-8 92 20 8 46 8 66 2 4-32 2-66-10-93-14-8-34-9-48-1Z" fill={PAPER} />
      <path d="M329 262c20 4 40 4 58 0M326 280c22 4 44 4 65 0M325 298c22 4 46 4 67 0M326 315c22 4 45 4 66 0" strokeWidth="2" />
      <g transform="translate(358 206) scale(1.28)">
        <Head x={0} y={0} hair="bun" turn={-8} />
      </g>
      <path d="M338 252c-14 16-20 28-22 42M382 252c4 18-2 34-22 48" strokeWidth="15" />
      <path d="M338 252c-14 16-20 28-22 42M382 252c4 18-2 34-22 48" strokeWidth="9.5" stroke={PAPER} />
      <path d="M298 268l32 12 34-8 4 34-36 10-36-14Z" fill={PAPER} />
      <path d="M330 280l2 36M304 280l18 7M305 290l18 6M340 286l20-5M341 296l20-5" strokeWidth="2" />
      {/* side table */}
      <path d="M176 288c26-4 56-4 82 0 3 6 2 9 0 12-27 3-55 3-82 0-3-4-3-8 0-12Z" fill={PAPER} />
      <path d="M192 302l-8 88M242 302l9 88M189 346c18 2 38 2 57 0" />
      <path d="M200 256c10-2 20-2 30 0 1 12-1 22-6 30h-18c-6-9-7-19-6-30Z" fill={INK} />
      <path d="M230 262c12-3 13 14-3 15M208 246c-4-6 4-9 0-16M220 246c-4-6 4-9 0-16" strokeWidth="2" />
      {/* cat */}
      <path d="M94 390c-10-24 0-52 20-58l-2-18 12 9c6-2 11-2 16 0l10-9 0 20c4 10 1 18-6 22 10 10 12 22 10 34Z" fill={INK} />
      <path d="M94 388c-22 4-34-8-28-24 3-8 12-6 10 1" strokeWidth="6" />
      <path d="M122 336h.1M139 336h.1" stroke={PAPER} strokeWidth="3.6" />
      <path d="M130 343l-2 3h4ZM112 344l-12-2M112 348l-11 3M150 344l10-3M150 348l10 2" stroke={PAPER} strokeWidth="1.4" />
      {/* plant */}
      <path d="M22 346c14-2 28-2 42 0l-6 44H29Z" fill={PAPER} />
      <path d="M43 346c-2-30-20-38-30-56 18 0 28 12 30 30 0-24 6-44 24-58 4 24-8 44-24 58" fill={PAPER} />
    </Drawing>
  );
}
