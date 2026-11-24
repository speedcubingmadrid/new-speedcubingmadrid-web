import { useEffect, useState } from 'react';
import { Button, Group, Text } from '@mantine/core';
import { errorMessage } from '../lib/errors';
import { ReasonDialog } from './dialogs';

const AUTO_HIDE_MS = 30_000;

interface SensitiveFieldProps {
  label: string;
  /** False when the person has no such data on file. */
  available: boolean;
  /** Reveals the value; the reason is logged by the API. Returns the text to display. */
  reveal: (reason: string) => Promise<string | null>;
}

/** Masked value that is only shown after giving a reason (logged), and hides again after 30 s. */
export function SensitiveField({ label, available, reveal }: SensitiveFieldProps) {
  const [value, setValue] = useState<string | null>(null);
  const [asking, setAsking] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (value === null) return;
    const timer = setTimeout(() => setValue(null), AUTO_HIDE_MS);
    return () => clearTimeout(timer);
  }, [value]);

  const submit = async (reason: string) => {
    setBusy(true);
    setError(null);
    try {
      setValue((await reveal(reason)) ?? 'Sin dato');
      setAsking(false);
    } catch (e) {
      setError(errorMessage(e));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Group gap="sm" wrap="nowrap" align="center">
      <Text fw={500} w={160}>
        {label}
      </Text>
      {!available ? (
        <Text c="dimmed">Sin dato</Text>
      ) : value !== null ? (
        <>
          <Text ff="monospace">{value}</Text>
          <Button size="compact-sm" variant="subtle" onClick={() => setValue(null)}>
            Ocultar
          </Button>
        </>
      ) : (
        <>
          <Text c="dimmed" aria-label="Valor oculto">
            ••••••••
          </Text>
          <Button size="compact-sm" variant="light" onClick={() => setAsking(true)}>
            Mostrar
          </Button>
        </>
      )}
      <ReasonDialog
        opened={asking}
        title={`Mostrar ${label.toLowerCase()}`}
        description="El acceso a datos sensibles queda registrado con tu correo y el motivo."
        submitLabel="Mostrar"
        loading={busy}
        error={error}
        onSubmit={(reason) => void submit(reason)}
        onClose={() => {
          setAsking(false);
          setError(null);
        }}
      />
    </Group>
  );
}
