import { describeStatus } from '@/lib/ui/status';
import { StatusMark } from '@/components/icons';
import { getI18n } from '@/lib/i18n/server';

/**
 * Status pill: mark + prose label. The label is the accessible name; the SVG is
 * decorative. Rendered as a real <p> rather than a bare <span> so it is announced
 * without needing role=status (which would imply live-region semantics we do
 * not want for a settled state).
 */
export async function StatusPill({ status }: { status: string }) {
  const { t } = await getI18n();
  const { tone, label, glyph } = describeStatus(status, t);

  return (
    <p className="status" data-tone={tone} data-glyph={glyph}>
      <StatusMark tone={tone} />
      <span>{label}</span>
    </p>
  );
}