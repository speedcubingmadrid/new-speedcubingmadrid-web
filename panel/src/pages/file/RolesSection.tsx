import { useState } from "react";
import {
  Alert,
  Button,
  Card,
  Checkbox,
  Group,
  Stack,
  Text,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { useUpdatePersonRoles } from "../../api/client";
import type { AdminRole, PersonFile } from "../../api/types";
import { errorMessage } from "../../lib/errors";
import { sameRoles, toggleRole, WEB_ROLES } from "../../lib/roles";

/** Web roles of the member account: they only decide whether the public site shows the "Panel" button. */
export function RolesSection({ person }: { person: PersonFile }) {
  const [roles, setRoles] = useState<AdminRole[]>(person.roles);
  const save = useUpdatePersonRoles(person.accountId);
  const dirty = !sameRoles(roles, person.roles);

  return (
    <Card withBorder>
      <Stack>
        <Title order={3}>Roles en la web</Title>
        <Text size="sm" c="dimmed">
          Con un rol, la web pública muestra a esta persona el botón «Panel».
          Para entrar al panel sigue haciendo falta el acceso de administración.
        </Text>
        <Stack gap="xs">
          {WEB_ROLES.map((r) => (
            <Checkbox
              key={r.value}
              value={r.value}
              label={r.label}
              checked={roles.includes(r.value)}
              onChange={(e) =>
                setRoles(toggleRole(roles, r.value, e.currentTarget.checked))
              }
            />
          ))}
        </Stack>
        {save.isError ? (
          <Alert color="red" role="alert">
            {errorMessage(save.error)}
          </Alert>
        ) : null}
        <Group>
          <Button
            disabled={!dirty}
            loading={save.isPending}
            onClick={() =>
              save.mutate(roles, {
                onSuccess: () =>
                  notifications.show({
                    color: "green",
                    message: "Roles guardados.",
                  }),
              })
            }
          >
            Guardar roles
          </Button>
        </Group>
      </Stack>
    </Card>
  );
}
