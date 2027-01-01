import { type ReactNode, useState } from "react";
import { Link } from "react-router";
import { Anchor, Button, Card, Group, Stack, Table, Text, Title } from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { type UnlinkedMember, useDismissWcaMatch, useSendWcaReminders, useWcaPending } from "../../api/league";
import { ErrorNotice, Loading } from "../../components/common";
import { ConfirmDialog } from "../../components/dialogs";
import { errorMessage } from "../../lib/errors";
import { formatDate, formatDateTime } from "../../lib/format";
import { remindersSentText } from "../../lib/league";

/**
 * Members without a WCA ID (PR 5b): who has no WCA account linked (they get "Vincula tu cuenta de la WCA" after each Madrid
 * competition, or now from here), who is waiting for the WCA to assign the ID, and the "¿Eres tú?" name matches.
 */
export function WcaPendingPage() {
  const list = useWcaPending();
  const send = useSendWcaReminders();
  const dismiss = useDismissWcaMatch();
  const [confirmAll, setConfirmAll] = useState(false);
  if (list.isPending) return <Loading />;
  if (list.isError) return <ErrorNotice error={list.error} onRetry={() => void list.refetch()} />;
  const fail = (error: unknown) => notifications.show({ color: "red", message: errorMessage(error) });
  const remind = (accountIds: string[] | null) =>
    send.mutate(accountIds, {
      onSuccess: (r) => notifications.show({ message: remindersSentText(r.sent, r.skipped) }),
      onError: fail,
    });
  const { withoutWcaAccount, waitingWcaId, matches } = list.data;
  return (
    <Stack>
      <Title order={2}>Socios sin WCA</Title>
      <Text size="sm" c="dimmed">
        Socios que todavía no tienen WCA ID y por eso no participan en la Liga. Tres días después de cada competición de Madrid
        reciben solos el recordatorio «Vincula tu cuenta de la WCA» (los menores, en el correo de sus tutores); desde aquí se
        puede enviar cuando quieras (como mucho uno al día por persona).
      </Text>

      <Card withBorder>
        <Group justify="space-between" mb="xs">
          <Title order={3} size="h4">
            Sin cuenta de la WCA vinculada ({withoutWcaAccount.length})
          </Title>
          <Button size="xs" disabled={withoutWcaAccount.length === 0} loading={send.isPending} onClick={() => setConfirmAll(true)}>
            Enviar recordatorio a todos
          </Button>
        </Group>
        {withoutWcaAccount.length === 0 ? (
          <Text>Todos los socios tienen la cuenta de la WCA vinculada.</Text>
        ) : (
          <MembersTable
            rows={withoutWcaAccount}
            testId="wca-unlinked"
            action={(m) => (
              <Button size="xs" variant="subtle" disabled={send.isPending} onClick={() => remind([m.accountId])}>
                Enviar recordatorio
              </Button>
            )}
          />
        )}
      </Card>

      <Card withBorder>
        <Title order={3} size="h4" mb="xs">
          Con la cuenta de la WCA vinculada, esperando su WCA ID ({waitingWcaId.length})
        </Title>
        <Text size="sm" c="dimmed" mb="xs">
          Han vinculado su cuenta de la WCA pero aún no han competido. Cada noche se comprueba si la WCA les ha asignado el WCA ID;
          cuando lo tengan entrarán solos en la Liga.
        </Text>
        {waitingWcaId.length === 0 ? <Text>Nadie.</Text> : <MembersTable rows={waitingWcaId} testId="wca-waiting" />}
      </Card>

      <Card withBorder>
        <Title order={3} size="h4" mb="xs">
          Coincidencias «¿Eres tú?» ({matches.length})
        </Title>
        <Text size="sm" c="dimmed" mb="xs">
          WCA ID nuevos de una competición de Madrid con un nombre como el de un socio sin WCA. Se le ha enviado un correo para
          que la vincule él mismo; nunca se vincula solo por el nombre. Desaparecen cuando el socio vincula un WCA ID.
        </Text>
        {matches.length === 0 ? (
          <Text>No hay coincidencias pendientes.</Text>
        ) : (
          <Table.ScrollContainer minWidth={720}>
            <Table data-testid="wca-matches">
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Socio</Table.Th>
                  <Table.Th>WCA ID</Table.Th>
                  <Table.Th>Nombre en la WCA</Table.Th>
                  <Table.Th>Competición</Table.Th>
                  <Table.Th>Correo enviado</Table.Th>
                  <Table.Th />
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {matches.map((m) => (
                  <Table.Tr key={m.id}>
                    <Table.Td>
                      <Anchor component={Link} to={`/ficha/${m.accountId}`}>
                        {m.name}
                      </Anchor>
                    </Table.Td>
                    <Table.Td>
                      <Anchor href={`https://www.worldcubeassociation.org/persons/${m.wcaId}`} target="_blank" rel="noreferrer">
                        {m.wcaId}
                      </Anchor>
                    </Table.Td>
                    <Table.Td>{m.wcaName}</Table.Td>
                    <Table.Td>{m.competitionName ?? m.competitionId}</Table.Td>
                    <Table.Td>{formatDate(m.createdAt)}</Table.Td>
                    <Table.Td>
                      <Button size="xs" variant="subtle" color="gray" disabled={dismiss.isPending} onClick={() => dismiss.mutate(m.id, { onError: fail })}>
                        Descartar
                      </Button>
                    </Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        )}
      </Card>

      <ConfirmDialog
        opened={confirmAll}
        title="Enviar recordatorio a todos"
        message={`Se enviará «Vincula tu cuenta de la WCA» a ${withoutWcaAccount.length} socios (salvo a quien ya lo haya recibido hoy).`}
        confirmLabel="Enviar"
        loading={send.isPending}
        onConfirm={() => {
          remind(null);
          setConfirmAll(false);
        }}
        onClose={() => setConfirmAll(false)}
      />
    </Stack>
  );
}

function MembersTable({ rows, testId, action }: { rows: UnlinkedMember[]; testId: string; action?: (m: UnlinkedMember) => ReactNode }) {
  return (
    <Table.ScrollContainer minWidth={560}>
      <Table data-testid={testId}>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Socio</Table.Th>
            <Table.Th>Usuario</Table.Th>
            <Table.Th>Último recordatorio</Table.Th>
            {action ? <Table.Th /> : null}
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {rows.map((m) => (
            <Table.Tr key={m.accountId}>
              <Table.Td>
                <Anchor component={Link} to={`/ficha/${m.accountId}`}>
                  {m.name}
                </Anchor>
              </Table.Td>
              <Table.Td>{m.username}</Table.Td>
              <Table.Td>{m.lastReminderAt ? formatDateTime(m.lastReminderAt) : "—"}</Table.Td>
              {action ? <Table.Td>{action(m)}</Table.Td> : null}
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
}
