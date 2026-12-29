import { useState } from "react";
import { Button, Card, Group, SimpleGrid, Stack, Text, Title } from "@mantine/core";
import { notifications } from "@mantine/notifications";
import {
  useAccountSecurity,
  useCloseSessions,
  useResetTwoFactor,
  useUnlinkWca,
  useUnlockAccount,
} from "../../api/security";
import type { PersonFile } from "../../api/types";
import { ErrorNotice, Loading } from "../../components/common";
import { ReasonDialog } from "../../components/dialogs";
import { errorMessage } from "../../lib/errors";
import {
  canCloseSessions,
  canResetTwoFactor,
  canUnlinkWca,
  canUnlock,
  lockLabel,
  twoFactorLabel,
} from "../../lib/security";

type Action = "reset" | "unlock" | "close" | "wca" | null;

function Item({ label, children }: { label: string; children: React.ReactNode }) {
  return (
    <div>
      <Text size="xs" c="dimmed">
        {label}
      </Text>
      <Text>{children}</Text>
    </div>
  );
}

/**
 * "Seguridad de la cuenta": state of the second factor, lockout, sessions and WCA link, and the board actions for a member who
 * cannot sign in. Each needs a reason (audited) and a recent sign-in; the global modal handles `reauth_required`.
 */
export function SecuritySection({ person }: { person: PersonFile }) {
  const id = person.accountId;
  const security = useAccountSecurity(id);
  const reset = useResetTwoFactor(id);
  const unlock = useUnlockAccount(id);
  const close = useCloseSessions(id);
  const unlinkWca = useUnlinkWca(id);
  const [action, setAction] = useState<Action>(null);

  const done = (message: string) => {
    notifications.show({ color: "green", message });
    setAction(null);
  };
  const dismiss = () => {
    reset.reset();
    unlock.reset();
    close.reset();
    unlinkWca.reset();
    setAction(null);
  };

  if (security.isPending) return <Loading />;
  if (security.isError)
    return <ErrorNotice error={security.error} onRetry={() => void security.refetch()} />;
  const state = security.data;

  return (
    <Card withBorder>
      <Stack>
        <Title order={3}>Seguridad de la cuenta</Title>
        <SimpleGrid cols={{ base: 1, sm: 2, md: 4 }}>
          <Item label="Verificación en dos pasos">{twoFactorLabel(state)}</Item>
          <Item label="Bloqueo por intentos fallidos">{lockLabel(state)}</Item>
          <Item label="Sesiones abiertas">{state.sessionsActive}</Item>
        </SimpleGrid>
        <Text size="sm" c="dimmed">
          Para una persona que ha perdido el móvil y los códigos de recuperación. Cada acción queda registrada con
          su motivo y pide confirmar tu identidad de nuevo si hace tiempo que entraste.
        </Text>
        <Group>
          <Button
            color="red"
            variant="light"
            disabled={!canResetTwoFactor(state)}
            onClick={() => setAction("reset")}
          >
            Restablecer verificación en dos pasos
          </Button>
          <Button variant="light" disabled={!canUnlock(state)} onClick={() => setAction("unlock")}>
            Desbloquear cuenta
          </Button>
          <Button variant="light" disabled={!canCloseSessions(state)} onClick={() => setAction("close")}>
            Cerrar todas las sesiones
          </Button>
          <Button variant="light" disabled={!canUnlinkWca(state)} onClick={() => setAction("wca")}>
            Desvincular la WCA
          </Button>
        </Group>
      </Stack>

      <ReasonDialog
        key={`wca-${action === "wca"}`}
        opened={action === "wca"}
        title="Desvincular la cuenta de la WCA"
        warning="Hazlo solo a petición de la persona o si la cuenta está vinculada a una cuenta de la WCA que no es la suya."
        description="Se quitan el vínculo con la WCA y el WCA ID de la ficha, se cierran todas sus sesiones y se le envía un correo para que elija una contraseña. Después podrá volver a vincular su cuenta de la WCA."
        submitLabel="Desvincular"
        danger
        loading={unlinkWca.isPending}
        error={unlinkWca.isError ? errorMessage(unlinkWca.error) : null}
        onSubmit={(reason) => unlinkWca.mutate({ reason }, { onSuccess: () => done("WCA desvinculada.") })}
        onClose={dismiss}
      />

      <ReasonDialog
        key={`reset-${action === "reset"}`}
        opened={action === "reset"}
        title="Restablecer la verificación en dos pasos"
        warning="Comprueba la identidad de la persona por otra vía (videollamada, llamada a un teléfono que ya tengas de ella o en persona) antes de continuar. Quien controle el correo y la contraseña podría entrar sin segundo factor."
        description="Se borran el secreto del autenticador y todos los códigos de recuperación, se cierran todas sus sesiones y se le avisa por correo. Podrá entrar solo con la contraseña y volver a activarla cuando quiera."
        confirmText={person.username}
        submitLabel="Restablecer"
        danger
        loading={reset.isPending}
        error={reset.isError ? errorMessage(reset.error) : null}
        onSubmit={(reason, confirm) =>
          reset.mutate({ reason, confirm }, { onSuccess: () => done("Verificación en dos pasos restablecida.") })
        }
        onClose={dismiss}
      />
      <ReasonDialog
        key={`unlock-${action === "unlock"}`}
        opened={action === "unlock"}
        title="Desbloquear la cuenta"
        description="Quita el bloqueo por intentos fallidos para que la persona pueda volver a intentarlo ahora."
        submitLabel="Desbloquear"
        loading={unlock.isPending}
        error={unlock.isError ? errorMessage(unlock.error) : null}
        onSubmit={(reason) => unlock.mutate({ reason }, { onSuccess: () => done("Cuenta desbloqueada.") })}
        onClose={dismiss}
      />
      <ReasonDialog
        key={`close-${action === "close"}`}
        opened={action === "close"}
        title="Cerrar todas las sesiones"
        description="La persona saldrá de todos sus dispositivos y tendrá que volver a entrar. La contraseña y la verificación en dos pasos no cambian."
        submitLabel="Cerrar sesiones"
        loading={close.isPending}
        error={close.isError ? errorMessage(close.error) : null}
        onSubmit={(reason) => close.mutate({ reason }, { onSuccess: () => done("Sesiones cerradas.") })}
        onClose={dismiss}
      />
    </Card>
  );
}
