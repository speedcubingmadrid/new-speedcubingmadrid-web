import {
  Alert,
  Anchor,
  Badge,
  Card,
  Group,
  Stack,
  Table,
  Text,
  Title,
} from "@mantine/core";
import { useSystem } from "../api/client";
import type { AuditEntry, RecurringJob } from "../api/types";
import { ErrorNotice, Loading } from "../components/common";
import { auditActionLabel, formatDateTime } from "../lib/format";

function jobStateColor(state: string | null): string {
  if (state === "Succeeded") return "green";
  if (state === "Failed") return "red";
  return "gray";
}

function Jobs({ enabled, jobs }: { enabled: boolean; jobs: RecurringJob[] }) {
  if (!enabled)
    return (
      <Text c="dimmed">
        Las tareas programadas están desactivadas en este entorno.
      </Text>
    );
  if (jobs.length === 0)
    return <Text c="dimmed">No hay tareas programadas.</Text>;
  return (
    <Table.ScrollContainer minWidth={700}>
      <Table striped>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Tarea</Table.Th>
            <Table.Th>Cron</Table.Th>
            <Table.Th>Última ejecución</Table.Th>
            <Table.Th>Estado</Table.Th>
            <Table.Th>Próxima ejecución</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {jobs.map((job) => (
            <Table.Tr key={job.id}>
              <Table.Td>{job.id}</Table.Td>
              <Table.Td>
                <code>{job.cron}</code>
              </Table.Td>
              <Table.Td>{formatDateTime(job.lastExecution)}</Table.Td>
              <Table.Td>
                {job.lastState ? (
                  <Badge variant="light" color={jobStateColor(job.lastState)}>
                    {job.lastState}
                  </Badge>
                ) : (
                  "—"
                )}
              </Table.Td>
              <Table.Td>{formatDateTime(job.nextExecution)}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

function AuditTable({ rows }: { rows: AuditEntry[] }) {
  if (rows.length === 0)
    return <Text c="dimmed">Todavía no hay registros.</Text>;
  return (
    <Table.ScrollContainer minWidth={800}>
      <Table striped>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Fecha</Table.Th>
            <Table.Th>Quién</Table.Th>
            <Table.Th>Acción</Table.Th>
            <Table.Th>Entidad</Table.Th>
            <Table.Th>Identificador</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((row) => (
            <Table.Tr key={row.id}>
              <Table.Td>{formatDateTime(row.occurredAt)}</Table.Td>
              <Table.Td>{row.actorEmail ?? "Sistema"}</Table.Td>
              <Table.Td>{auditActionLabel(row.action)}</Table.Td>
              <Table.Td>{row.entity}</Table.Td>
              <Table.Td>{row.entityId ?? "—"}</Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}

/** M4.8: recurring jobs, backup heartbeat and the last 100 audit entries. */
export function SystemPage() {
  const system = useSystem();
  if (system.isPending) return <Loading />;
  if (system.isError)
    return (
      <ErrorNotice error={system.error} onRetry={() => void system.refetch()} />
    );
  const data = system.data;

  return (
    <Stack gap="lg">
      <Group justify="space-between">
        <Title order={2}>Sistema</Title>
        <Anchor
          href="/admin/hangfire"
          target="_blank"
          rel="noreferrer"
          size="sm"
        >
          Abrir el panel de tareas (Hangfire)
        </Anchor>
      </Group>

      <Card withBorder>
        <Title order={4} mb="sm">
          Tareas programadas
        </Title>
        <Jobs enabled={data.hangfireEnabled} jobs={data.jobs} />
      </Card>

      <Card withBorder>
        <Title order={4} mb="sm">
          Copia de seguridad
        </Title>
        {data.backupLastSuccess ? (
          <Text>
            Última copia correcta: {formatDateTime(data.backupLastSuccess)}
          </Text>
        ) : (
          <Alert color="yellow" role="status">
            No hay constancia de ninguna copia de seguridad.{" "}
            {data.backupConfigured
              ? "Falta el archivo de latido o no se puede leer."
              : "El latido todavía no está configurado en este entorno."}
          </Alert>
        )}
      </Card>

      <Card withBorder>
        <Title order={4} mb="sm">
          Últimos 100 registros de auditoría
        </Title>
        <AuditTable rows={data.audit} />
      </Card>
    </Stack>
  );
}
