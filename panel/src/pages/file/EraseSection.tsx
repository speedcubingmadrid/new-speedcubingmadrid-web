import { useState } from "react";
import { useNavigate } from "react-router";
import { Button, Card, Group, Stack, Text, Title } from "@mantine/core";
import { useMe } from "../../api/client";
import type { PersonFile } from "../../api/types";
import { EraseAccountModal, type EraseTarget } from "../../components/EraseAccountModal";
import { isOwnAccount } from "../../lib/privacy";

/** "Borrar cuenta" at the end of the person file (board): same erasure as from a request in "Privacidad". */
export function EraseSection({ person }: { person: PersonFile }) {
  const me = useMe();
  const navigate = useNavigate();
  const [target, setTarget] = useState<EraseTarget | null>(null);
  const own = isOwnAccount(person.accountId, me.data?.accountId);

  return (
    <Card withBorder>
      <Stack gap="sm">
        <Title order={3}>Borrar cuenta</Title>
        <Text size="sm">
          Borra los datos personales de esta cuenta (por ejemplo, cuentas duplicadas, de prueba o de alguien
          que lo ha pedido por otro canal). Si la persona es socia o tiene una cuota activa, primero hay que
          darla de baja. Pide el motivo y confirmar tu identidad.
        </Text>
        {own ? (
          <Text size="sm" c="dimmed">
            No puedes borrar tu propia cuenta desde el panel.
          </Text>
        ) : null}
        <Group>
          <Button
            color="red"
            variant="outline"
            disabled={own}
            onClick={() => setTarget({ accountId: person.accountId, username: person.username })}
          >
            Borrar cuenta…
          </Button>
        </Group>
      </Stack>
      <EraseAccountModal
        key={target?.accountId ?? "none"}
        target={target}
        onClose={() => setTarget(null)}
        onErased={() => void navigate("/personas")}
      />
    </Card>
  );
}
