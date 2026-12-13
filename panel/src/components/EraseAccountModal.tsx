import { useState } from "react";
import { Alert, Button, Group, Modal, Stack, TextInput } from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { useEraseAccount } from "../api/privacy";
import { errorMessage } from "../lib/errors";
import { confirmationMatches } from "../lib/privacy";

export interface EraseTarget {
  accountId: string;
  username: string | null;
}

/**
 * "Borrar la cuenta": typed user name + reason, then `POST /api/admin/privacy/accounts/{id}/erase` (recent sign-in; the
 * global re-authentication modal handles `reauth_required`). Used from "Privacidad" (a member's request) and the person file.
 */
export function EraseAccountModal({
  target,
  defaultReason = "",
  onClose,
  onErased,
}: {
  target: EraseTarget | null;
  defaultReason?: string;
  onClose: () => void;
  onErased?: () => void;
}) {
  const erase = useEraseAccount();
  const [typed, setTyped] = useState("");
  const [reason, setReason] = useState(defaultReason);
  const username = target?.username ?? null;
  const ready =
    confirmationMatches(typed, username) && reason.trim().length >= 3;

  const submit = () => {
    if (!target) return;
    erase.mutate(
      {
        accountId: target.accountId,
        confirm: typed.trim(),
        reason: reason.trim(),
      },
      {
        onSuccess: () => {
          notifications.show({ color: "green", message: "Cuenta borrada." });
          setTyped("");
          onClose();
          onErased?.();
        },
      },
    );
  };

  return (
    <Modal
      opened={target !== null}
      onClose={onClose}
      title="Borrar la cuenta"
      centered
    >
      <Stack>
        <Alert color="red" title="No se puede deshacer">
          Se borra todo lo relacionado con la cuenta (perfil, datos del tutor,
          pagos, consentimientos, periodos de socio y correos guardados), se
          cierran sus sesiones y la cuenta queda anonimizada. Lo que la ley
          obliga a conservar se guarda solo cifrado durante 6 años, y el
          registro de auditoría se mantiene. Si la persona sigue siendo socia,
          da de baja su cuota antes.
        </Alert>
        <TextInput
          label={`Escribe el usuario «${username ?? ""}» para confirmar`}
          value={typed}
          onChange={(e) => setTyped(e.currentTarget.value)}
          autoComplete="off"
        />
        <TextInput
          label="Motivo (queda en el registro)"
          value={reason}
          maxLength={200}
          onChange={(e) => setReason(e.currentTarget.value)}
        />
        {erase.isError ? (
          <Alert color="red">{errorMessage(erase.error)}</Alert>
        ) : null}
        <Group justify="flex-end">
          <Button
            variant="default"
            onClick={onClose}
            disabled={erase.isPending}
          >
            Cancelar
          </Button>
          <Button
            color="red"
            onClick={submit}
            disabled={!ready}
            loading={erase.isPending}
          >
            Borrar cuenta
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
}
