import { Link } from "react-router";
import { Anchor, Badge, Card, Stack, Table, Text, Title } from "@mantine/core";
import { useFamilyRequests, type FamilyRequestItem } from "../../api/league";
import { ErrorNotice, Loading } from "../../components/common";
import { formatDateTime } from "../../lib/format";
import { familyKindLabel, familyStatusColor, familyStatusLabel } from "../../lib/league";

/** Familiares inbox: join and leave requests sent from "Mi cuenta"; pending first, then the last resolved ones. */
export function FamilyRequestsPage() {
  const list = useFamilyRequests();
  if (list.isPending) return <Loading />;
  if (list.isError) return <ErrorNotice error={list.error} onRetry={() => void list.refetch()} />;
  const pending = list.data.items.filter((r) => r.status === "pending");
  const resolved = list.data.items.filter((r) => r.status !== "pending");
  return (
    <Stack>
      <Title order={2}>Familiares</Title>
      <Text size="sm" c="dimmed">
        Solicitudes para entrar o salir de la División Familiares de la Liga AMS. Abre cada una para ver el perfil de la WCA
        del socio y aprobarla (eligiendo desde qué temporada) o rechazarla con un motivo, que se le envía por correo.
      </Text>
      <Text data-testid="family-size">
        {list.data.seasonName
          ? `Familiares tiene ${list.data.familyParticipants ?? 0} participantes en ${list.data.seasonName} (hacen falta al menos 3 para que se dispute).`
          : "No hay ninguna temporada en curso."}
      </Text>
      <Card withBorder>
        <Title order={3} size="h4" mb="xs">
          Pendientes
        </Title>
        {pending.length === 0 ? <Text>No hay solicitudes pendientes.</Text> : <RequestsTable rows={pending} testId="family-pending" />}
      </Card>
      {resolved.length > 0 ? (
        <Card withBorder>
          <Title order={3} size="h4" mb="xs">
            Resueltas
          </Title>
          <RequestsTable rows={resolved} testId="family-resolved" />
        </Card>
      ) : null}
    </Stack>
  );
}

function RequestsTable({ rows, testId }: { rows: FamilyRequestItem[]; testId: string }) {
  return (
    <Table.ScrollContainer minWidth={720}>
      <Table data-testid={testId}>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Fecha</Table.Th>
            <Table.Th>Socio</Table.Th>
            <Table.Th>WCA ID</Table.Th>
            <Table.Th>Pide</Table.Th>
            <Table.Th>Enviada por</Table.Th>
            <Table.Th>Comentario</Table.Th>
            <Table.Th>Estado</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((r) => (
            <Table.Tr key={r.id}>
              <Table.Td>{formatDateTime(r.createdAt)}</Table.Td>
              <Table.Td>
                <Anchor component={Link} to={`/liga/familiares/${r.id}`}>
                  {r.name}
                </Anchor>
              </Table.Td>
              <Table.Td>{r.wcaId ?? "—"}</Table.Td>
              <Table.Td>{familyKindLabel(r.kind)}</Table.Td>
              <Table.Td>{r.requestedByName ? `${r.requestedByName} (tutor)` : "El socio"}</Table.Td>
              <Table.Td>{r.comment ?? "—"}</Table.Td>
              <Table.Td>
                <Badge color={familyStatusColor(r.status)}>{familyStatusLabel(r.status)}</Badge>
                {r.status === "approved" && r.seasonName ? <Text size="xs">Desde {r.seasonName}</Text> : null}
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}
