import { useSyncExternalStore } from 'react';
import { Alert, Button, Group, Modal, Stack, Text } from '@mantine/core';
import { reauth } from '../api/client';

/** "Por seguridad, confirma que sigues siendo tú": shown when a sensitive call needs a fresh sign-in (see `api/reauth.ts`). */
export function ReauthModal() {
  const state = useSyncExternalStore(reauth.subscribe, reauth.getState);
  return (
    <Modal
      opened={state.open}
      onClose={() => reauth.cancel()}
      title="Confirma tu identidad"
      centered
      closeOnClickOutside={false}
      closeOnEscape={!state.busy}
    >
      <Stack>
        <Text>Por seguridad, confirma que sigues siendo tú.</Text>
        {state.error ? (
          <Alert color="red" role="alert">
            {state.error}
          </Alert>
        ) : null}
        <Group justify="flex-end">
          <Button variant="default" onClick={() => reauth.cancel()} disabled={state.busy}>
            Cancelar
          </Button>
          <Button onClick={() => void reauth.confirm()} loading={state.busy}>
            Continuar
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
}
