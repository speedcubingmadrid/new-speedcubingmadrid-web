import { useState } from "react";
import { Link, useParams } from "react-router";
import {
  Alert,
  Anchor,
  Badge,
  Button,
  Card,
  Checkbox,
  Group,
  Loader,
  Modal,
  NativeSelect,
  NumberInput,
  Stack,
  Table,
  Text,
  TextInput,
  Textarea,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import {
  type ParticipantItem,
  type SeasonDetail,
  useAdjust,
  useAdjustments,
  useCandidates,
  useCloseProposal,
  useCloseSeason,
  useCompetitionResults,
  useParticipants,
  useProcessCompetition,
  useRemoveCompetition,
  useRescore,
  useSeason,
  useSetCompetition,
  useStartProposal,
  useStartSeason,
  useExportStandings,
  useUpdateSeason,
} from "../../api/league";
import { ErrorNotice, Loading } from "../../components/common";
import { ConfirmDialog } from "../../components/dialogs";
import { saveBlob } from "../../lib/download";
import { errorMessage } from "../../lib/errors";
import { formatDate, formatDateTime } from "../../lib/format";
import {
  CATEGORY_OPTIONS,
  categoryLabel,
  groupByDivision,
  jobActive,
  jobKindLabel,
  jobOutcome,
  movementLabel,
  seasonStatusColor,
  seasonStatusLabel,
  trackLabel,
} from "../../lib/league";
import { SeasonForm } from "./SeasonForm";

const fail = (error: unknown) => notifications.show({ color: "red", message: errorMessage(error) });

export function LeagueSeasonPage() {
  const { id = "" } = useParams();
  const season = useSeason(id);

  if (season.isPending) return <Loading />;
  if (season.isError) return <ErrorNotice error={season.error} onRetry={() => void season.refetch()} />;
  const s = season.data;
  const busy = jobActive(s.lastJob?.status);
  // Changes whenever a job finishes or the season changes, so the dependent lists reload.
  const version = `${s.lastJob?.id ?? ""}:${s.lastJob?.status ?? ""}:${s.status}:${s.competitions.map((c) => c.processedAt ?? "").join()}`;

  return (
    <Stack>
      <Anchor component={Link} to="/liga" size="sm">
        ← Temporadas
      </Anchor>
      <Group>
        <Title order={2}>{s.name}</Title>
        <Badge color={seasonStatusColor(s.status)}>{seasonStatusLabel(s.status)}</Badge>
      </Group>
      <JobBanner season={s} />
      <SummaryCard season={s} busy={busy} />
      <CompetitionsCard season={s} busy={busy} version={version} />
      <StandingsCard season={s} busy={busy} version={version} />
    </Stack>
  );
}

function JobBanner({ season }: { season: SeasonDetail }) {
  const job = season.lastJob;
  if (!job) return null;
  const active = jobActive(job.status);
  return (
    <Alert
      color={active ? "blue" : job.status === "failed" ? "red" : "green"}
      title={`${jobKindLabel(job.kind)}${job.competitionId ? ` · ${job.competitionId}` : ""}`}
      data-testid="league-job"
    >
      <Group gap="xs">
        {active ? <Loader size="xs" /> : null}
        <Text size="sm">{jobOutcome(job)}</Text>
        {job.finishedAt ? (
          <Text size="xs" c="dimmed">
            {formatDateTime(job.finishedAt)}
          </Text>
        ) : null}
      </Group>
    </Alert>
  );
}

function SummaryCard({ season: s, busy }: { season: SeasonDetail; busy: boolean }) {
  const [rebalance, setRebalance] = useState(false);
  const [editing, setEditing] = useState(false);
  const [confirm, setConfirm] = useState<"start" | "close" | null>(null);
  const proposal = useStartProposal(s.id);
  const start = useStartSeason(s.id);
  const rescore = useRescore(s.id);
  const closeProposal = useCloseProposal(s.id);
  const close = useCloseSeason(s.id);
  const update = useUpdateSeason(s.id);
  const exportCsv = useExportStandings(s.id);

  return (
    <Card withBorder>
      <Stack gap="xs">
        <Text size="sm">
          {formatDate(s.startsOn)} – {formatDate(s.endsOn)} · N = {s.maxPerDivision} · X = {s.maxPoints} · Familiares: {s.familyMaxPoints} puntos
        </Text>
        <Text size="sm" c="dimmed">
          Liga: {s.events.join(", ")} · Familiares: {s.familyEvents.join(", ")}
        </Text>
        {s.divisionSizes.length > 0 ? (
          <Text size="sm" data-testid="league-divisions">
            Divisiones: {s.divisionSizes.map((n, i) => `${i + 1}.ª ${n}`).join(" · ")} · Familiares: {s.familyParticipants}
            {s.familyParticipants > 0 && !s.familyHeld ? " (no se disputa: hacen falta 3)" : ""}
          </Text>
        ) : null}
        <Group mt="xs">
          {s.status === "draft" ? (
            <>
              <Checkbox
                label="Reequilibrar por SOR AMS (ignora las divisiones de la temporada anterior)"
                checked={rebalance}
                onChange={(e) => setRebalance(e.currentTarget.checked)}
              />
              <Button variant="light" disabled={busy} loading={proposal.isPending} onClick={() => proposal.mutate(rebalance, { onError: fail })}>
                {s.proposedAt ? "Recalcular la propuesta" : "Calcular la propuesta de inicio"}
              </Button>
              <Button disabled={busy || !s.proposedAt} onClick={() => setConfirm("start")}>
                Empezar la temporada
              </Button>
              <Button variant="subtle" onClick={() => setEditing(true)}>
                Editar
              </Button>
            </>
          ) : null}
          {s.status !== "draft" ? (
            <Button
              variant="subtle"
              loading={exportCsv.isPending}
              onClick={() =>
                exportCsv.mutate(undefined, {
                  onSuccess: ({ blob, filename }) => saveBlob(blob, filename ?? `liga-${s.code}.csv`),
                  onError: fail,
                })
              }
            >
              Exportar CSV
            </Button>
          ) : null}
          {s.status === "running" ? (
            <>
              <Button variant="light" disabled={busy} loading={rescore.isPending} onClick={() => rescore.mutate(undefined, { onError: fail })}>
                Recalcular todas las competiciones
              </Button>
              <Button variant="light" disabled={busy} loading={closeProposal.isPending} onClick={() => closeProposal.mutate(undefined, { onError: fail })}>
                Calcular la propuesta de cierre
              </Button>
            </>
          ) : null}
          {s.status === "closing" ? (
            <>
              <Button variant="light" disabled={busy} loading={closeProposal.isPending} onClick={() => closeProposal.mutate(undefined, { onError: fail })}>
                Recalcular la propuesta de cierre
              </Button>
              <Button color="red" disabled={busy} onClick={() => setConfirm("close")}>
                Cerrar la temporada
              </Button>
            </>
          ) : null}
        </Group>
        {s.status === "closing" ? (
          <Text size="sm" c="dimmed">
            Revisa abajo quién sube y quién baja (los empates en la plaza de ascenso se deciden con el SOR AMS de cierre). Al cerrar
            quedan fijas las divisiones de la próxima temporada.
          </Text>
        ) : null}
      </Stack>
      <ConfirmDialog
        opened={confirm !== null}
        title={confirm === "start" ? "Empezar la temporada" : "Cerrar la temporada"}
        message={
          confirm === "start"
            ? "Se publicará la clasificación con las divisiones de la propuesta y empezarán a contar las competiciones."
            : "Las divisiones de la próxima temporada quedarán fijadas con estos ascensos y descensos. No se puede deshacer."
        }
        confirmLabel={confirm === "start" ? "Empezar" : "Cerrar"}
        danger={confirm === "close"}
        loading={start.isPending || close.isPending}
        onConfirm={() => {
          const mutation = confirm === "start" ? start : close;
          mutation.mutate(undefined, { onSuccess: () => setConfirm(null), onError: fail });
        }}
        onClose={() => setConfirm(null)}
      />
      <Modal opened={editing} onClose={() => setEditing(false)} title="Editar temporada" size="lg">
        <SeasonForm
          initial={{
            code: s.code,
            name: s.name,
            startsOn: s.startsOn,
            endsOn: s.endsOn,
            maxPerDivision: s.maxPerDivision,
            maxPoints: s.maxPoints,
            familyMaxPoints: s.familyMaxPoints,
            events: s.events,
            familyEvents: s.familyEvents,
          }}
          submitLabel="Guardar"
          loading={update.isPending}
          error={update.error}
          onSubmit={(body) => update.mutate(body, { onSuccess: () => setEditing(false) })}
        />
      </Modal>
    </Card>
  );
}

function CompetitionsCard({ season: s, busy, version }: { season: SeasonDetail; busy: boolean; version: string }) {
  const editable = s.status !== "closed" && s.status !== "closing";
  const candidates = useCandidates(s.id, editable);
  const set = useSetCompetition(s.id);
  const remove = useRemoveCompetition(s.id);
  const process = useProcessCompetition(s.id);
  const [competitionId, setCompetitionId] = useState("");
  const [category, setCategory] = useState("bronze");
  const [showing, setShowing] = useState<string | null>(null);
  const notAdded = (candidates.data ?? []).filter((c) => !c.added && !c.cancelled);

  return (
    <Card withBorder>
      <Title order={3} size="h4" mb="xs">
        Competiciones
      </Title>
      {s.competitions.length === 0 ? <Text size="sm">Todavía no hay competiciones en la temporada.</Text> : null}
      {s.competitions.length > 0 ? (
        <Table.ScrollContainer minWidth={720}>
          <Table data-testid="league-competitions">
            <Table.Thead>
              <Table.Tr>
                <Table.Th>Competición</Table.Th>
                <Table.Th>Fechas</Table.Th>
                <Table.Th>Categoría</Table.Th>
                <Table.Th>Procesada</Table.Th>
                <Table.Th />
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {s.competitions.map((c) => (
                <Table.Tr key={c.competitionId}>
                  <Table.Td>
                    <Text size="sm">{c.name}</Text>
                    <Text size="xs" c="dimmed">
                      {c.competitionId}
                    </Text>
                  </Table.Td>
                  <Table.Td>{formatDate(c.startDate)}</Table.Td>
                  <Table.Td>
                    {editable ? (
                      <NativeSelect
                        size="xs"
                        aria-label={`Categoría de ${c.name}`}
                        value={c.category}
                        data={CATEGORY_OPTIONS}
                        onChange={(e) => set.mutate({ competitionId: c.competitionId, category: e.currentTarget.value }, { onError: fail })}
                      />
                    ) : (
                      categoryLabel(c.category)
                    )}
                  </Table.Td>
                  <Table.Td>
                    {c.processedAt ? (
                      <>
                        <Text size="sm">
                          {formatDateTime(c.processedAt)} · {c.scored} puntúan
                        </Text>
                        {c.rescorePending ? (
                          <Text size="xs" c="orange">
                            Categoría cambiada: los puntos se recalculan (si hay otra acción en marcha, esta noche).
                          </Text>
                        ) : null}
                      </>
                    ) : (
                      "—"
                    )}
                  </Table.Td>
                  <Table.Td>
                    <Group gap="xs" wrap="nowrap">
                      {s.status === "running" ? (
                        <>
                          <Button
                            size="xs"
                            variant="light"
                            disabled={busy}
                            onClick={() => process.mutate({ competitionId: c.competitionId, refresh: false }, { onError: fail })}
                          >
                            {c.processedAt ? "Reprocesar" : "Procesar"}
                          </Button>
                          {c.processedAt ? (
                            <Button
                              size="xs"
                              variant="subtle"
                              disabled={busy}
                              title="Vuelve a descargar los resultados de la WCA (si se han corregido)"
                              onClick={() => process.mutate({ competitionId: c.competitionId, refresh: true }, { onError: fail })}
                            >
                              Descargar de nuevo
                            </Button>
                          ) : null}
                        </>
                      ) : null}
                      {c.processedAt ? (
                        <Button size="xs" variant="subtle" onClick={() => setShowing(c.competitionId)}>
                          Resultados
                        </Button>
                      ) : null}
                      {editable ? (
                        <Button size="xs" variant="subtle" color="red" disabled={busy} onClick={() => remove.mutate(c.competitionId, { onError: fail })}>
                          Quitar
                        </Button>
                      ) : null}
                    </Group>
                  </Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      ) : null}
      {editable ? (
        <form
          onSubmit={(e) => {
            e.preventDefault();
            set.mutate(
              { competitionId, category },
              {
                onSuccess: () => setCompetitionId(""),
                onError: fail,
              },
            );
          }}
        >
          <Group align="end" mt="md">
            {notAdded.length > 0 ? (
              <NativeSelect
                label="Competiciones de Madrid en la temporada"
                value={competitionId}
                onChange={(e) => setCompetitionId(e.currentTarget.value)}
                data={[{ value: "", label: "Elige…" }, ...notAdded.map((c) => ({ value: c.id, label: `${c.name} (${formatDate(c.startDate)})` }))]}
              />
            ) : null}
            <TextInput
              label="o su identificador en la WCA"
              placeholder="MadridOpen2027"
              value={competitionId}
              onChange={(e) => setCompetitionId(e.currentTarget.value)}
            />
            <NativeSelect label="Categoría" value={category} onChange={(e) => setCategory(e.currentTarget.value)} data={CATEGORY_OPTIONS} />
            <Button type="submit" loading={set.isPending} disabled={competitionId.trim() === ""}>
              Añadir
            </Button>
          </Group>
        </form>
      ) : null}
      <ResultsModal seasonId={s.id} competitionId={showing} version={version} onClose={() => setShowing(null)} />
    </Card>
  );
}

function ResultsModal({ seasonId, competitionId, version, onClose }: { seasonId: string; competitionId: string | null; version: string; onClose: () => void }) {
  const results = useCompetitionResults(seasonId, competitionId, version);
  return (
    <Modal opened={competitionId !== null} onClose={onClose} title={`Resultados · ${competitionId ?? ""}`} size="xl">
      {results.isPending ? (
        <Loading />
      ) : results.isError ? (
        <ErrorNotice error={results.error} />
      ) : (
        groupByDivision(results.data).map((group) => (
          <Stack key={group.key} gap={4} mb="md">
            <Title order={4} size="h5">
              {group.title}
            </Title>
            <Table>
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Puesto</Table.Th>
                  <Table.Th>Nombre</Table.Th>
                  <Table.Th>SOR</Table.Th>
                  <Table.Th>General</Table.Th>
                  <Table.Th>Puntos</Table.Th>
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {group.rows.map((r) => (
                  <Table.Tr key={r.accountId}>
                    <Table.Td>
                      {r.divisionPosition}
                      {r.fullTie ? (
                        <Badge size="xs" ml={4} color="gray" title="Mismo SOR y mismo SOR AMS: los dos reciben los puntos del puesto más alto">
                          empate total
                        </Badge>
                      ) : r.tied ? (
                        <Badge size="xs" ml={4} title={`Desempate por SOR AMS: ${r.tieBreakSorAms ?? ""}`}>
                          empate
                        </Badge>
                      ) : null}
                    </Table.Td>
                    <Table.Td>
                      {r.name} <Text span size="xs" c="dimmed">{r.wcaId}</Text>
                    </Table.Td>
                    <Table.Td>{r.sor}</Table.Td>
                    <Table.Td>{r.overallPosition}</Table.Td>
                    <Table.Td>{r.points}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Stack>
        ))
      )}
    </Modal>
  );
}

function StandingsCard({ season: s, busy, version }: { season: SeasonDetail; busy: boolean; version: string }) {
  const participants = useParticipants(s.id, version);
  const adjustments = useAdjustments(s.id, version);
  const [adjusting, setAdjusting] = useState<ParticipantItem | null>(null);
  const started = s.status !== "draft";

  return (
    <Card withBorder>
      <Title order={3} size="h4" mb="xs">
        {started ? "Clasificación" : "Propuesta de divisiones"}
      </Title>
      {!started && !s.proposedAt ? <Text size="sm">Calcula la propuesta de inicio para ver los participantes y sus divisiones.</Text> : null}
      {participants.isError ? <ErrorNotice error={participants.error} /> : null}
      {(participants.data ?? []).length > 0
        ? groupByDivision(participants.data ?? []).map((group) => (
            <Stack key={group.key} gap={4} mb="md">
              <Title order={4} size="h5">
                {group.title} <Text span size="sm" c="dimmed">({group.rows.length})</Text>
              </Title>
              <Table.ScrollContainer minWidth={640}>
                <Table data-testid={`league-${group.key}`}>
                  <Table.Thead>
                    <Table.Tr>
                      <Table.Th>{started ? "Puesto" : "#"}</Table.Th>
                      <Table.Th>Nombre</Table.Th>
                      <Table.Th>WCA ID</Table.Th>
                      {started ? <Table.Th>Puntos</Table.Th> : null}
                      <Table.Th>SOR AMS</Table.Th>
                      {started ? <Table.Th /> : null}
                      {s.status === "running" ? <Table.Th /> : null}
                    </Table.Tr>
                  </Table.Thead>
                  <Table.Tbody>
                    {group.rows.map((p, i) => (
                      <Table.Tr key={p.accountId}>
                        <Table.Td>
                          {started ? (p.rank ?? "—") : i + 1}
                          {p.tied ? <Badge size="xs" ml={4}>empate</Badge> : null}
                        </Table.Td>
                        <Table.Td>
                          {p.name}
                          {p.joinedAs === "mid_season_join" ? <Text span size="xs" c="dimmed"> (a mitad de temporada)</Text> : null}
                        </Table.Td>
                        <Table.Td>{p.wcaId}</Table.Td>
                        {started ? <Table.Td>{p.points ?? 0}</Table.Td> : null}
                        <Table.Td>{p.sorAms}</Table.Td>
                        {started ? (
                          <Table.Td>
                            {movementLabel(p.movement) ? (
                              <Badge color={p.movement === "up" ? "green" : "red"}>
                                {movementLabel(p.movement)}
                                {p.nextDivision && p.track === "standard" ? ` a ${p.nextDivision}.ª` : ""}
                              </Badge>
                            ) : null}
                          </Table.Td>
                        ) : null}
                        {s.status === "running" ? (
                          <Table.Td>
                            <Button size="xs" variant="subtle" disabled={busy} onClick={() => setAdjusting(p)}>
                              Ajustar puntos
                            </Button>
                          </Table.Td>
                        ) : null}
                      </Table.Tr>
                    ))}
                  </Table.Tbody>
                </Table>
              </Table.ScrollContainer>
            </Stack>
          ))
        : null}
      {(adjustments.data ?? []).length > 0 ? (
        <>
          <Title order={4} size="h5" mt="sm">
            Ajustes manuales
          </Title>
          <Table>
            <Table.Tbody>
              {(adjustments.data ?? []).map((a) => (
                <Table.Tr key={a.id}>
                  <Table.Td>{formatDateTime(a.createdAt)}</Table.Td>
                  <Table.Td>{a.name}</Table.Td>
                  <Table.Td>{a.points > 0 ? `+${a.points}` : a.points}</Table.Td>
                  <Table.Td>{a.reason}</Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </>
      ) : null}
      <AdjustModal seasonId={s.id} person={adjusting} onClose={() => setAdjusting(null)} />
    </Card>
  );
}

function AdjustModal({ seasonId, person, onClose }: { seasonId: string; person: ParticipantItem | null; onClose: () => void }) {
  const adjust = useAdjust(seasonId);
  const [points, setPoints] = useState<number>(0);
  const [reason, setReason] = useState("");
  const close = () => {
    setPoints(0);
    setReason("");
    adjust.reset();
    onClose();
  };

  return (
    <Modal opened={person !== null} onClose={close} title={`Ajustar puntos · ${person?.name ?? ""} (${person ? trackLabel(person.track) : ""})`}>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          if (!person) return;
          adjust.mutate({ accountId: person.accountId, points, reason }, { onSuccess: close });
        }}
      >
        <Stack>
          <NumberInput label="Puntos (negativos para restar)" value={points} onChange={(v) => setPoints(Number(v) || 0)} required />
          <Textarea label="Motivo" description="Queda registrado." minLength={3} maxLength={500} value={reason} onChange={(e) => setReason(e.currentTarget.value)} required />
          {adjust.error ? <Alert color="red">{errorMessage(adjust.error)}</Alert> : null}
          <Group justify="end">
            <Button type="submit" loading={adjust.isPending} disabled={points === 0 || reason.trim().length < 3}>
              Guardar ajuste
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
