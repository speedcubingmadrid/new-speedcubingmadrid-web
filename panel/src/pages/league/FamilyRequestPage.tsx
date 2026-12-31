import { useState } from "react";
import { Link, useParams } from "react-router";
import { Alert, Anchor, Badge, Button, Card, Group, Select, SimpleGrid, Stack, Table, Text, Textarea, Title } from "@mantine/core";
import { notifications } from "@mantine/notifications";
import {
  useApproveFamilyRequest,
  useFamilyRequest,
  useRejectFamilyRequest,
  type FamilyRequestDetail,
} from "../../api/league";
import { ErrorNotice, Loading } from "../../components/common";
import { ConfirmDialog } from "../../components/dialogs";
import { errorMessage } from "../../lib/errors";
import { formatDateTime } from "../../lib/format";
import {
  eventName,
  familyStatusColor,
  familyStatusLabel,
  formatWcaResult,
  seasonStatusLabel,
  trackLabel,
} from "../../lib/league";

/** One Familiares request: the member, their place in the league, the WCA profile, and the board's decision. */
export function FamilyRequestPage() {
  const { id = "" } = useParams();
  const detail = useFamilyRequest(id);
  if (detail.isPending) return <Loading />;
  if (detail.isError) return <ErrorNotice error={detail.error} onRetry={() => void detail.refetch()} />;
  const { request, isMember, league } = detail.data;
  return (
    <Stack>
      <Anchor component={Link} to="/liga/familiares" size="sm">
        ← Familiares
      </Anchor>
      <Group>
        <Title order={2}>{request.name}</Title>
        <Badge color={familyStatusColor(request.status)}>{familyStatusLabel(request.status)}</Badge>
      </Group>
      <SimpleGrid cols={{ base: 1, md: 2 }}>
        <Card withBorder>
          <Title order={3} size="h4" mb="xs">
            Solicitud
          </Title>
          <Text>
            Pide <strong>{request.kind === "join" ? "entrar en" : "salir de"}</strong> la División Familiares.
          </Text>
          <Text size="sm">
            Enviada el {formatDateTime(request.createdAt)}
            {request.requestedByName ? ` por ${request.requestedByName} (tutor)` : " por el socio"}.
          </Text>
          <Text size="sm">Comentario: {request.comment ?? "—"}</Text>
          {request.status === "approved" ? <Text size="sm">Aprobada desde {request.seasonName}.</Text> : null}
          {request.status === "rejected" ? <Text size="sm">Motivo del rechazo: {request.reason}</Text> : null}
        </Card>
        <Card withBorder>
          <Title order={3} size="h4" mb="xs">
            Socio
          </Title>
          <Text>{isMember ? "Socio con la cuota al día." : "Ahora mismo no es socio."}</Text>
          {league ? (
            <Text size="sm">
              {league.seasonName}: {trackLabel(league.track)}
              {league.track === "standard" ? `, división ${league.division}` : ""}, {league.points} puntos
              {league.rank ? ` (puesto ${league.rank})` : ""}.
            </Text>
          ) : (
            <Text size="sm">No participa en la temporada en curso.</Text>
          )}
        </Card>
      </SimpleGrid>
      <ProfileCard detail={detail.data} />
      {request.status === "pending" ? <Decision detail={detail.data} /> : null}
    </Stack>
  );
}

function ProfileCard({ detail }: { detail: FamilyRequestDetail }) {
  const { profile, profileError } = detail;
  return (
    <Card withBorder>
      <Title order={3} size="h4" mb="xs">
        Perfil de la WCA
      </Title>
      {profileError === "no_wca_id" ? <Alert color="yellow">La cuenta no tiene WCA ID vinculado.</Alert> : null}
      {profileError === "wca_unavailable" ? (
        <Alert color="yellow">La WCA no responde. Recarga la página en unos minutos para ver el perfil.</Alert>
      ) : null}
      {profile ? (
        <Stack gap="xs">
          <Text>
            <Anchor href={`https://www.worldcubeassociation.org/persons/${profile.wcaId}`} target="_blank" rel="noopener noreferrer">
              {profile.name} ({profile.wcaId})
            </Anchor>
          </Text>
          <Text size="sm">
            {profile.competitionCount ?? "?"} competiciones
            {profile.firstYear ? `, la primera en ${profile.firstYear}` : ""}.
          </Text>
          {profile.level ? (
            <Text size="sm" data-testid="family-level">
              Nivel en Familiares ({profile.level.seasonName}): SOR AMS {profile.level.sorAms}; sería el {profile.level.position}.º de{" "}
              {profile.level.of} por nivel.
            </Text>
          ) : (
            <Text size="sm" c="dimmed">
              El nivel en Familiares se calcula cuando hay una temporada en curso o con la propuesta de inicio hecha.
            </Text>
          )}
          {profile.events.length === 0 ? (
            <Text size="sm">No tiene resultados oficiales.</Text>
          ) : (
            <Table.ScrollContainer minWidth={640}>
              <Table data-testid="family-profile">
                <Table.Thead>
                  <Table.Tr>
                    <Table.Th>Categoría</Table.Th>
                    <Table.Th>Single</Table.Th>
                    <Table.Th>Mundial</Table.Th>
                    <Table.Th>Nacional</Table.Th>
                    <Table.Th>Media</Table.Th>
                    <Table.Th>Mundial</Table.Th>
                    <Table.Th>Nacional</Table.Th>
                  </Table.Tr>
                </Table.Thead>
                <Table.Tbody>
                  {profile.events.map((e) => (
                    <Table.Tr key={e.eventId} fw={e.family ? 700 : undefined}>
                      <Table.Td>
                        {eventName(e.eventId)}{" "}
                        {e.family ? (
                          <Badge size="xs" variant="light">
                            Familiares
                          </Badge>
                        ) : null}
                      </Table.Td>
                      <Table.Td>{formatWcaResult(e.eventId, "single", e.singleBest)}</Table.Td>
                      <Table.Td>{e.singleWorldRank ?? "—"}</Table.Td>
                      <Table.Td>{e.singleNationalRank ?? "—"}</Table.Td>
                      <Table.Td>{formatWcaResult(e.eventId, "average", e.averageBest)}</Table.Td>
                      <Table.Td>{e.averageWorldRank ?? "—"}</Table.Td>
                      <Table.Td>{e.averageNationalRank ?? "—"}</Table.Td>
                    </Table.Tr>
                  ))}
                </Table.Tbody>
              </Table>
            </Table.ScrollContainer>
          )}
        </Stack>
      ) : null}
    </Card>
  );
}

function Decision({ detail }: { detail: FamilyRequestDetail }) {
  const { request, seasons } = detail;
  const approve = useApproveFamilyRequest(request.id);
  const reject = useRejectFamilyRequest(request.id);
  const initial = seasons.find((s) => s.status === "running") ?? seasons[0];
  const [seasonId, setSeasonId] = useState<string | null>(initial?.id ?? null);
  const [reason, setReason] = useState("");
  const [confirm, setConfirm] = useState<"approve" | "reject" | null>(null);
  const season = seasons.find((s) => s.id === seasonId);
  const running = season?.status === "running";
  const join = request.kind === "join";
  const approveMessage = running
    ? `${request.name} ${join ? "pasa a Familiares" : "vuelve a la Liga normal"} desde ya en ${season.name}: se calcula su nivel para ${join ? "Familiares" : "la Liga normal"}, se recalculan todas las competiciones procesadas y se le envía un correo.${join && (season.standardPoints ?? 0) > 0 ? ` Pierde los ${season.standardPoints} puntos que tiene en la Liga normal.` : ""}`
    : `${request.name} ${join ? "estará en Familiares" : "volverá a la Liga normal"} desde ${season?.name ?? ""}, que aún no ha empezado: se aplica al calcular su propuesta de inicio (si ya estaba calculada, hay que volver a calcularla). Se le envía un correo.`;

  return (
    <Card withBorder>
      <Title order={3} size="h4" mb="xs">
        Decisión
      </Title>
      {seasons.length === 0 ? (
        <Alert color="yellow">No hay ninguna temporada en curso ni en preparación: crea la próxima temporada para poder aprobarla.</Alert>
      ) : (
        <Group align="end">
          <Select
            label="Desde la temporada"
            data={seasons.map((s) => ({ value: s.id, label: `${s.name} (${seasonStatusLabel(s.status).toLowerCase()})` }))}
            value={seasonId}
            onChange={setSeasonId}
            allowDeselect={false}
            w={320}
          />
          <Button onClick={() => setConfirm("approve")} disabled={!season}>
            Aprobar
          </Button>
        </Group>
      )}
      {season && running && join && (season.standardPoints ?? 0) > 0 ? (
        <Alert color="orange" mt="sm" data-testid="family-points-warning">
          Tiene {season.standardPoints} puntos en la Liga normal de esta temporada: si entra ahora en Familiares, los pierde.
        </Alert>
      ) : null}
      <Group align="end" mt="md">
        <Textarea
          label="Motivo del rechazo (se envía al socio)"
          value={reason}
          onChange={(e) => setReason(e.currentTarget.value)}
          maxLength={500}
          autosize
          minRows={2}
          w={480}
        />
        <Button color="red" variant="light" onClick={() => setConfirm("reject")} disabled={reason.trim().length < 3}>
          Rechazar
        </Button>
      </Group>
      <ConfirmDialog
        opened={confirm === "approve"}
        title="Aprobar la solicitud"
        message={approveMessage}
        confirmLabel="Aprobar"
        loading={approve.isPending}
        onConfirm={() =>
          seasonId &&
          approve.mutate(seasonId, {
            onSuccess: (result) => {
              setConfirm(null);
              notifications.show({
                color: "green",
                message: result.proposalReset
                  ? "Aprobada. La propuesta de inicio de esa temporada se ha anulado: vuelve a calcularla."
                  : result.rescoreSeasonId
                    ? "Aprobada. Se están recalculando las competiciones de la temporada."
                    : "Aprobada.",
              });
            },
            onError: (error) => {
              setConfirm(null);
              notifications.show({ color: "red", message: errorMessage(error) });
            },
          })
        }
        onClose={() => setConfirm(null)}
      />
      <ConfirmDialog
        opened={confirm === "reject"}
        title="Rechazar la solicitud"
        message={`Se enviará a ${request.name} un correo con el motivo: «${reason.trim()}».`}
        confirmLabel="Rechazar"
        danger
        loading={reject.isPending}
        onConfirm={() =>
          reject.mutate(reason.trim(), {
            onSuccess: () => {
              setConfirm(null);
              notifications.show({ color: "green", message: "Rechazada. Se ha enviado el motivo al socio." });
            },
            onError: (error) => {
              setConfirm(null);
              notifications.show({ color: "red", message: errorMessage(error) });
            },
          })
        }
        onClose={() => setConfirm(null)}
      />
    </Card>
  );
}
