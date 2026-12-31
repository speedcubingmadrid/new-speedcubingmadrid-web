import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { Anchor, Badge, Button, Card, Group, Modal, Stack, Table, Text, TextInput, Title } from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { useAddOptOut, useCreateSeason, useOptOuts, useRemoveOptOut, useSeasons } from "../../api/league";
import { ErrorNotice, Loading } from "../../components/common";
import { ConfirmDialog } from "../../components/dialogs";
import { errorMessage } from "../../lib/errors";
import { formatDate, formatDateTime } from "../../lib/format";
import { seasonStatusColor, seasonStatusLabel } from "../../lib/league";
import { SeasonForm, emptySeason } from "./SeasonForm";

export function LeagueSeasonsPage() {
  const seasons = useSeasons();
  const create = useCreateSeason();
  const navigate = useNavigate();
  const [creating, setCreating] = useState(false);

  return (
    <Stack>
      <Group justify="space-between">
        <Title order={2}>Liga AMS</Title>
        <Button onClick={() => setCreating(true)}>Nueva temporada</Button>
      </Group>
      <Text size="sm" c="dimmed">
        Temporadas de la Liga AMS y de Familiares. Las clasificaciones se calculan aquí y la web pública solo las muestra.
      </Text>
      {seasons.isPending ? (
        <Loading />
      ) : seasons.isError ? (
        <ErrorNotice error={seasons.error} onRetry={() => void seasons.refetch()} />
      ) : seasons.data.length === 0 ? (
        <Text>Todavía no hay temporadas.</Text>
      ) : (
        <Table.ScrollContainer minWidth={640}>
          <Table data-testid="league-seasons">
            <Table.Thead>
              <Table.Tr>
                <Table.Th>Temporada</Table.Th>
                <Table.Th>Fechas</Table.Th>
                <Table.Th>Estado</Table.Th>
                <Table.Th>Participantes</Table.Th>
                <Table.Th>Competiciones</Table.Th>
              </Table.Tr>
            </Table.Thead>
            <Table.Tbody>
              {seasons.data.map((s) => (
                <Table.Tr key={s.id}>
                  <Table.Td>
                    <Anchor component={Link} to={`/liga/${s.id}`}>
                      {s.name}
                    </Anchor>
                  </Table.Td>
                  <Table.Td>
                    {formatDate(s.startsOn)} – {formatDate(s.endsOn)}
                  </Table.Td>
                  <Table.Td>
                    <Badge color={seasonStatusColor(s.status)}>{seasonStatusLabel(s.status)}</Badge>
                  </Table.Td>
                  <Table.Td>{s.participants}</Table.Td>
                  <Table.Td>{s.competitions}</Table.Td>
                </Table.Tr>
              ))}
            </Table.Tbody>
          </Table>
        </Table.ScrollContainer>
      )}
      <OptOutsCard />
      <Modal opened={creating} onClose={() => setCreating(false)} title="Nueva temporada" size="lg">
        <SeasonForm
          initial={emptySeason()}
          submitLabel="Crear temporada"
          loading={create.isPending}
          error={create.error}
          onSubmit={(body) =>
            create.mutate(body, {
              onSuccess: (created) => {
                setCreating(false);
                void navigate(`/liga/${created.id}`);
              },
            })
          }
        />
      </Modal>
    </Stack>
  );
}

/** "No participa" (reglamento 5): marked by WCA ID; the person leaves the running season and is skipped by new ones. */
function OptOutsCard() {
  const list = useOptOuts();
  const add = useAddOptOut();
  const remove = useRemoveOptOut();
  const [unmarking, setUnmarking] = useState<{ accountId: string; name: string; wcaId: string | null } | null>(null);
  const [wcaId, setWcaId] = useState("");
  const [confirming, setConfirming] = useState(false);
  const mark = () =>
    add.mutate(wcaId, {
      onSuccess: () => {
        setConfirming(false);
        setWcaId("");
        notifications.show({ color: "green", message: "Marcado como «no participa»." });
      },
      onError: (error) => {
        setConfirming(false);
        notifications.show({ color: "red", message: errorMessage(error) });
      },
    });

  return (
    <Card withBorder>
      <Title order={3} size="h4" mb="xs">
        No participan
      </Title>
      <Text size="sm" c="dimmed" mb="sm">
        Socios que han pedido a la junta no participar en la Liga. Al marcarlos salen de la temporada en curso (se recalculan las
        competiciones) y no entran en las siguientes hasta que se quite la marca.
      </Text>
      <form
        onSubmit={(e) => {
          e.preventDefault();
          setConfirming(true);
        }}
      >
        <ConfirmDialog
          opened={confirming}
          title="Marcar «no participa»"
          message={`${wcaId.trim().toUpperCase()} saldrá de la temporada en curso y se recalcularán todas las competiciones procesadas: pierde sus puntos, los demás suben de puesto y reciben los puntos de su nuevo puesto. Si después se quita la marca, no vuelve a esta temporada, solo a las siguientes.`}
          confirmLabel="Marcar"
          danger
          loading={add.isPending}
          onConfirm={mark}
          onClose={() => setConfirming(false)}
        />
        <Group align="end">
          <TextInput label="WCA ID" placeholder="2015GARC01" value={wcaId} onChange={(e) => setWcaId(e.currentTarget.value)} />
          <Button type="submit" loading={add.isPending} disabled={wcaId.trim().length !== 10}>
            Marcar
          </Button>
        </Group>
      </form>
      {list.data && list.data.length > 0 ? (
        <Table mt="sm">
          <Table.Tbody>
            {list.data.map((o) => (
              <Table.Tr key={o.accountId}>
                <Table.Td>{o.name}</Table.Td>
                <Table.Td>{o.wcaId ?? "—"}</Table.Td>
                <Table.Td>{formatDateTime(o.createdAt)}</Table.Td>
                <Table.Td>
                  <Button size="xs" variant="subtle" loading={remove.isPending} onClick={() => setUnmarking(o)}>
                    Quitar la marca
                  </Button>
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      ) : null}
      <ConfirmDialog
        opened={unmarking !== null}
        title="Quitar la marca «no participa»"
        message={`${unmarking?.name ?? ""}${unmarking?.wcaId ? ` (${unmarking.wcaId})` : ""} volverá a participar en la Liga a partir de la próxima temporada (no entra en la que está en curso). Comprueba que es la persona correcta.`}
        confirmLabel="Quitar la marca"
        loading={remove.isPending}
        onConfirm={() =>
          unmarking &&
          remove.mutate(unmarking.accountId, {
            onSuccess: () => {
              setUnmarking(null);
              notifications.show({ color: "green", message: "Marca quitada." });
            },
            onError: (error) => {
              setUnmarking(null);
              notifications.show({ color: "red", message: errorMessage(error) });
            },
          })
        }
        onClose={() => setUnmarking(null)}
      />
    </Card>
  );
}
