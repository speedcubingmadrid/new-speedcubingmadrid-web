import { useState } from "react";
import { zodResolver } from "@hookform/resolvers/zod";
import { useForm } from "react-hook-form";
import {
  Alert,
  Badge,
  Button,
  Card,
  Group,
  SimpleGrid,
  Stack,
  Text,
  TextInput,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { useRevealBirthDate, useUpdatePerson } from "../../api/client";
import type { PersonFile } from "../../api/types";
import { SensitiveField } from "../../components/SensitiveField";
import { errorMessage } from "../../lib/errors";
import { formatDate, formatDateTime } from "../../lib/format";
import { personEditSchema, type PersonEditForm } from "../../lib/schemas";

function Item({
  label,
  children,
}: {
  label: string;
  children: React.ReactNode;
}) {
  return (
    <div>
      <Text size="xs" c="dimmed">
        {label}
      </Text>
      <Text>{children}</Text>
    </div>
  );
}

function EditForm({
  person,
  onDone,
}: {
  person: PersonFile;
  onDone: () => void;
}) {
  const update = useUpdatePerson(person.accountId);
  const {
    register,
    handleSubmit,
    formState: { errors },
  } = useForm<PersonEditForm>({
    resolver: zodResolver(personEditSchema),
    defaultValues: {
      firstName: person.firstName,
      lastName: person.lastName,
      wcaId: person.wcaId ?? "",
    },
  });

  const submit = handleSubmit((values) => {
    update.mutate(
      {
        firstName: values.firstName,
        lastName: values.lastName,
        wcaId: values.wcaId === "" ? null : values.wcaId,
        version: person.version,
      },
      {
        onSuccess: () => {
          notifications.show({ color: "green", message: "Datos guardados." });
          onDone();
        },
      },
    );
  });

  return (
    <form onSubmit={(e) => void submit(e)} noValidate>
      <Stack>
        <SimpleGrid cols={{ base: 1, sm: 3 }}>
          <TextInput
            label="Nombre"
            error={errors.firstName?.message}
            {...register("firstName")}
          />
          <TextInput
            label="Apellidos"
            error={errors.lastName?.message}
            {...register("lastName")}
          />
          <TextInput
            label="WCA ID"
            error={errors.wcaId?.message}
            {...register("wcaId")}
          />
        </SimpleGrid>
        {update.isError ? (
          <Alert color="red" role="alert">
            {errorMessage(update.error)}
          </Alert>
        ) : null}
        <Group>
          <Button type="submit" loading={update.isPending}>
            Guardar
          </Button>
          <Button
            variant="default"
            onClick={onDone}
            disabled={update.isPending}
          >
            Cancelar
          </Button>
        </Group>
      </Stack>
    </form>
  );
}

export function PersonSection({ person }: { person: PersonFile }) {
  const [editing, setEditing] = useState(false);
  const revealBirthDate = useRevealBirthDate(person.accountId);

  return (
    <Card withBorder>
      <Stack>
        <Group justify="space-between">
          <Title order={3}>Datos de la persona</Title>
          {editing ? null : (
            <Button
              variant="light"
              size="compact-md"
              onClick={() => setEditing(true)}
            >
              Editar
            </Button>
          )}
        </Group>
        {editing ? (
          <EditForm person={person} onDone={() => setEditing(false)} />
        ) : (
          <SimpleGrid cols={{ base: 1, sm: 2, md: 3 }}>
            <Item label="Nombre">{person.firstName}</Item>
            <Item label="Apellidos">{person.lastName}</Item>
            <Item label="Usuario">{person.username}</Item>
            <Item label="Correo">
              {person.email}{" "}
              {person.emailConfirmed ? null : (
                <Badge color="yellow" size="xs">
                  sin confirmar
                </Badge>
              )}
            </Item>
            <Item label="WCA ID">{person.wcaId ?? "—"}</Item>
            <Item label="Cuenta de la WCA">
              {person.wcaUserId == null ? (
                "No vinculada"
              ) : (
                <>
                  Vinculada (usuario n.º {person.wcaUserId}){" "}
                  <Badge size="xs" color="blue">
                    entra con la WCA
                  </Badge>
                </>
              )}
            </Item>
            <Item label="Alta">{formatDate(person.createdAt)}</Item>
            <Item label="Edad">
              {person.age === null ? "—" : `${person.age} años`}{" "}
              {person.isMinor ? (
                <Badge size="xs" color="grape">
                  menor
                </Badge>
              ) : null}
            </Item>
            <Item label="Sesiones activas">{person.sessionsActive}</Item>
            <Item label="Bloqueada">{person.lockedOut ? "Sí" : "No"}</Item>
          </SimpleGrid>
        )}
        <SensitiveField
          label="Fecha de nacimiento"
          available
          reveal={async (reason) => {
            const result = await revealBirthDate.mutateAsync(reason);
            return result.birthDate
              ? formatDate(result.birthDate.slice(0, 10))
              : null;
          }}
        />
        <Text size="xs" c="dimmed">
          Cuenta creada el {formatDateTime(person.createdAt)}.
        </Text>
      </Stack>
    </Card>
  );
}
