import { useState } from "react";
import { Alert, Badge, Button, Card, Group, Modal, Stack, Table, Text, TextInput, Textarea, Title } from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { zodResolver } from "@hookform/resolvers/zod";
import { useForm } from "react-hook-form";
import {
  useAddGuardian,
  useEndGuardianship,
  useGuardianships,
  type BoardGuardianshipItem,
} from "../../api/guardianships";
import type { PersonFile } from "../../api/types";
import { ErrorNotice, Loading } from "../../components/common";
import { ReasonDialog } from "../../components/dialogs";
import { errorMessage } from "../../lib/errors";
import { addGuardianSchema, type AddGuardianForm } from "../../lib/schemas";

const dateFormat = new Intl.DateTimeFormat("es-ES", { dateStyle: "medium" });

function period(item: BoardGuardianshipItem): string {
  const since = dateFormat.format(new Date(item.since));
  return item.until ? `${since} – ${dateFormat.format(new Date(item.until))}` : `desde ${since}`;
}

function GuardianshipTable({
  items,
  empty,
  onEnd,
}: {
  items: BoardGuardianshipItem[];
  empty: string;
  onEnd: (item: BoardGuardianshipItem) => void;
}) {
  if (items.length === 0)
    return (
      <Text size="sm" c="dimmed">
        {empty}
      </Text>
    );
  return (
    <Table striped>
      <Table.Thead>
        <Table.Tr>
          <Table.Th>Persona</Table.Th>
          <Table.Th>Periodo</Table.Th>
          <Table.Th>Estado</Table.Th>
          <Table.Th />
        </Table.Tr>
      </Table.Thead>
      <Table.Tbody>
        {items.map((item) => (
          <Table.Tr key={item.guardianshipId}>
            <Table.Td>
              {item.name} <Text span size="sm" c="dimmed">({item.username})</Text>
            </Table.Td>
            <Table.Td>{period(item)}</Table.Td>
            <Table.Td>
              {item.active ? <Badge color="green">Activa</Badge> : <Badge color="gray">Terminada</Badge>}
              {item.addedByBoard ? (
                <Text span size="xs" c="dimmed">
                  {" "}
                  por la Junta
                </Text>
              ) : null}
            </Table.Td>
            <Table.Td>
              {item.active ? (
                <Button size="xs" variant="light" color="red" onClick={() => onEnd(item)}>
                  Terminar
                </Button>
              ) : null}
            </Table.Td>
          </Table.Tr>
        ))}
      </Table.Tbody>
    </Table>
  );
}

function AddGuardianDialog({
  opened,
  loading,
  error,
  onSubmit,
  onClose,
}: {
  opened: boolean;
  loading: boolean;
  error: string | null;
  onSubmit: (values: AddGuardianForm) => void;
  onClose: () => void;
}) {
  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<AddGuardianForm>({
    resolver: zodResolver(addGuardianSchema),
    defaultValues: { guardianUsername: "", reason: "" },
  });
  const close = () => {
    reset();
    onClose();
  };
  return (
    <Modal opened={opened} onClose={close} title="Añadir tutor" centered>
      <form onSubmit={handleSubmit(onSubmit)} noValidate>
        <Stack>
          <Text size="sm">
            Para cuando el tutor no puede invitar a otro (por ejemplo, el único tutor ha fallecido o ha perdido la
            patria potestad). El nuevo tutor debe tener cuenta propia y ser mayor de edad. Se avisa por correo a los
            tutores.
          </Text>
          <TextInput
            label="Usuario del nuevo tutor"
            autoComplete="off"
            data-autofocus
            error={errors.guardianUsername?.message}
            {...register("guardianUsername")}
          />
          <Textarea
            label="Motivo"
            description="Queda registrado. Entre 3 y 200 caracteres."
            autosize
            minRows={2}
            error={errors.reason?.message ?? error}
            {...register("reason")}
          />
          <Group justify="flex-end">
            <Button variant="default" onClick={close} disabled={loading}>
              Cancelar
            </Button>
            <Button type="submit" loading={loading}>
              Añadir tutor
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}

/**
 * "Tutelas": who tutors this account and whom it tutors (history included). The board adds a guardian by user name or ends
 * a guardianship, each with a reason (audited) and a recent sign-in.
 */
export function GuardianshipsSection({ person }: { person: PersonFile }) {
  const id = person.accountId;
  const data = useGuardianships(id);
  const add = useAddGuardian(id);
  const end = useEndGuardianship(id);
  const [adding, setAdding] = useState(false);
  const [ending, setEnding] = useState<BoardGuardianshipItem | null>(null);

  if (data.isPending) return <Loading />;
  if (data.isError) return <ErrorNotice error={data.error} onRetry={() => void data.refetch()} />;
  const { guardians, wards } = data.data;
  if (guardians.length === 0 && wards.length === 0 && person.isMinor !== true) {
    // Adults without any guardianship: nothing to show (they can still be added as guardian from the child's file).
    return null;
  }

  return (
    <Card withBorder>
      <Stack>
        <Group justify="space-between">
          <Title order={3}>Tutelas</Title>
          {person.isMinor === true ? (
            <Button variant="light" onClick={() => setAdding(true)}>
              Añadir tutor
            </Button>
          ) : null}
        </Group>
        <Title order={4}>Tutores de esta cuenta</Title>
        <GuardianshipTable items={guardians} empty="Nadie tutela esta cuenta." onEnd={setEnding} />
        {wards.length > 0 ? (
          <>
            <Title order={4}>Cuentas que tutela</Title>
            <GuardianshipTable items={wards} empty="" onEnd={setEnding} />
          </>
        ) : null}
        {guardians.every((g) => !g.active) && person.isMinor === true ? (
          <Alert color="orange">
            Este menor no tiene ningún tutor activo: nadie puede gestionar su cuenta. Añade un tutor.
          </Alert>
        ) : null}
      </Stack>

      <AddGuardianDialog
        key={`add-${adding}`}
        opened={adding}
        loading={add.isPending}
        error={add.isError ? errorMessage(add.error) : null}
        onSubmit={(values) =>
          add.mutate(values, {
            onSuccess: () => {
              notifications.show({ color: "green", message: "Tutor añadido." });
              setAdding(false);
            },
          })
        }
        onClose={() => {
          add.reset();
          setAdding(false);
        }}
      />
      <ReasonDialog
        key={`end-${ending?.guardianshipId ?? "none"}`}
        opened={ending !== null}
        title="Terminar la tutela"
        warning="Si es el único tutor de un menor sin acceso propio, nadie podrá gestionar su cuenta hasta que añadas otro."
        description={`Termina la tutela con ${ending?.name ?? ""}. Se avisa por correo al tutor y dejará de poder entrar en la cuenta al momento.`}
        submitLabel="Terminar"
        danger
        loading={end.isPending}
        error={end.isError ? errorMessage(end.error) : null}
        onSubmit={(reason) =>
          ending &&
          end.mutate(
            { guardianshipId: ending.guardianshipId, reason },
            {
              onSuccess: () => {
                notifications.show({ color: "green", message: "Tutela terminada." });
                setEnding(null);
              },
            },
          )
        }
        onClose={() => {
          end.reset();
          setEnding(null);
        }}
      />
    </Card>
  );
}
