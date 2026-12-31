import { AlertTriangle, CircleCheck, CircleDashed } from 'lucide-react';

import { Badge } from '@/components/ui/badge';
import { describeStatus, type StatusTone } from '@/lib/ui/status';
import { getI18n } from '@/lib/i18n/server';

const LOOK = {
  live: { tone: 'blue', Icon: CircleDashed },
  good: { tone: 'green', Icon: CircleCheck },
  alert: { tone: 'red', Icon: AlertTriangle },
} as const satisfies Record<StatusTone, unknown>;

/** The status in words, with a sign of its own shape: colour is never the only difference. */
export async function StatusPill({ status }: { status: string }) {
  const { t } = await getI18n();
  const { tone, label } = describeStatus(status, t);
  const { tone: color, Icon } = LOOK[tone];
  return (
    <Badge tone={color}>
      <Icon size={14} strokeWidth={1.75} aria-hidden="true" />
      {label}
    </Badge>
  );
}
