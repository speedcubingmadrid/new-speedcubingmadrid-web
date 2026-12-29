import { useEffect, useState } from 'react';
import { http } from '../../lib/client/http';
import { forgetHeaderBeforeWca, wcaStartUrl, type WcaConfig } from '../../lib/client/wca';

/** Whether the WCA sign-in is offered (WCA client configured, or the dev simulator). Null while loading. */
export function useWcaEnabled(): boolean | null {
  const [enabled, setEnabled] = useState<boolean | null>(null);
  useEffect(() => {
    http
      .get<WcaConfig>('/api/auth/wca')
      .then((c) => setEnabled(c.enabled))
      .catch(() => setEnabled(false));
  }, []);
  return enabled;
}

interface Props {
  enabled: boolean | null;
  returnUrl?: string | null;
  label?: string;
}

/** "Entrar con la WCA": a plain link, the API redirects to the WCA and back. */
export default function WcaButton({ enabled, returnUrl, label = 'Entrar con la WCA' }: Props) {
  if (!enabled) return null;
  return (
    <p className="wca-signin">
      <a
        className="btn btn--secondary"
        href={wcaStartUrl(returnUrl)}
        onClick={forgetHeaderBeforeWca}
      >
        {label}
      </a>
    </p>
  );
}
