import { useState, type ReactNode } from "react";
import { Link } from "react-router";
import { Alert, Anchor, Button, Card, Group, List, SimpleGrid, Stack, Table, Text, Title } from "@mantine/core";
import { useDashboard } from "../api/client";
import { useFamilyRequests } from "../api/league";
import {
  useDismissDuplicate,
  usePendings,
  useReviewWcaConflict,
  type PendingPerson,
  type Pendings,
} from "../api/pendings";
import type { Dashboard, Me } from "../api/types";
import { ErrorNotice, Loading } from "../components/common";
import { errorMessage } from "../lib/errors";
import { formatDateTime } from "../lib/format";
import { conflictKindLabel, pendingCount, personName } from "../lib/pendings";

const CARDS: { key: keyof Dashboard; label: string }[] = [
  { key: "activeMembers", label: "Socios activos" },
  { key: "scheduledCancellations", label: "Bajas programadas" },
  { key: "paymentPending", label: "Pagos pendientes" },
  { key: "joinedLast30Days", label: "Altas (30 días)" },
  { key: "endedLast30Days", label: "Bajas (30 días)" },
  { key: "minors", label: "Menores" },
];

function Cards() {
  const dashboard = useDashboard();
  if (dashboard.isPending) return <Loading />;
  if (dashboard.isError)
    return (
      <ErrorNotice
        error={dashboard.error}
        onRetry={() => void dashboard.refetch()}
      />
    );
  return (
    <SimpleGrid cols={{ base: 1, xs: 2, md: 3 }}>
        {CARDS.map((card) => (
          <Card key={card.key} withBorder padding="lg">
            <Text size="sm" c="dimmed">
              {card.label}
            </Text>
            <Text fz={32} fw={700}>
              {dashboard.data[card.key]}
            </Text>
          </Card>
        ))}
    </SimpleGrid>
  );
}

function DeletionRequests() {
  const dashboard = useDashboard();
  if (!dashboard.data) return null; // loading and errors are shown by the cards
  const deletions = dashboard.data.pendingDeletionRequests ?? 0;
  return (
    <PendingSection title="Peticiones de borrado" count={deletions}>
        {deletions > 0 && (
          <Text>
            Hay peticiones de borrado de datos sin resolver.{" "}
            <Anchor component={Link} to="/privacidad">
              Ir a Privacidad
            </Anchor>
          </Text>
        )}
    </PendingSection>
  );
}

/** Familiares requests waiting for the board (PR 4b). */
function FamilyRequests() {
  const list = useFamilyRequests();
  if (!list.data) return null; // a failure here must not hide the rest of the home page
  const pending = list.data.items.filter((r) => r.status === "pending").length;
  return (
    <PendingSection title="Solicitudes de Familiares" count={pending}>
      {pending > 0 && (
        <Text>
          Hay solicitudes para entrar o salir de la División Familiares.{" "}
          <Anchor component={Link} to="/liga/familiares">
            Ir a Familiares
          </Anchor>
        </Text>
      )}
    </PendingSection>
  );
}

function PendingSection({
  title,
  count,
  children,
}: {
  title: string;
  count: number;
  children?: ReactNode;
}) {
  return (
    <Card withBorder padding="lg" data-testid="pending-section">
      <Group justify="space-between" mb={count > 0 ? "sm" : 0}>
        <Title order={3} size="h4">
          {title}
        </Title>
        <Text c={count > 0 ? "orange" : "dimmed"} fw={count > 0 ? 700 : 400}>
          {pendingCount(count)}
        </Text>
      </Group>
      {count > 0 && children}
    </Card>
  );
}

function PersonLink({ person }: { person: PendingPerson | null | undefined }) {
  if (!person) return <Text span>Cuenta eliminada</Text>;
  return (
    <Anchor component={Link} to={`/ficha/${person.accountId}`}>
      {personName(person)} ({person.username})
    </Anchor>
  );
}

function WcaConflicts({ items }: { items: Pendings["wcaConflicts"] }) {
  const review = useReviewWcaConflict();
  return (
    <PendingSection title="Conflictos de WCA ID" count={items.length}>
      <Text size="sm" c="dimmed" mb="sm">
        Alguien intentó usar un WCA ID que ya tiene otra cuenta. Revisa las dos fichas (corrige el WCA ID o
        desvincula la WCA si hace falta) y márcalo como revisado.
      </Text>
      {review.isError && <Alert color="red">{errorMessage(review.error)}</Alert>}
      <Table.ScrollContainer minWidth={640}>
        <Table>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Fecha</Table.Th>
              <Table.Th>WCA ID</Table.Th>
              <Table.Th>Qué pasó</Table.Th>
              <Table.Th>Cuenta que lo tiene</Table.Th>
              <Table.Th>Cuenta que lo intentó</Table.Th>
              <Table.Th />
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {items.map((c) => (
              <Table.Tr key={c.id}>
                <Table.Td>{formatDateTime(c.createdAt)}</Table.Td>
                <Table.Td>{c.wcaId ?? "—"}</Table.Td>
                <Table.Td>{conflictKindLabel(c.kind)}</Table.Td>
                <Table.Td>
                  <PersonLink person={c.owner} />
                </Table.Td>
                <Table.Td>{c.attempted ? <PersonLink person={c.attempted} /> : "Alta nueva (sin cuenta)"}</Table.Td>
                <Table.Td>
                  <Button
                    size="xs"
                    variant="default"
                    loading={review.isPending && review.variables === c.id}
                    onClick={() => review.mutate(c.id)}
                  >
                    Marcar como revisado
                  </Button>
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </PendingSection>
  );
}

function Duplicates({ items }: { items: Pendings["possibleDuplicates"] }) {
  const dismiss = useDismissDuplicate();
  const [confirming, setConfirming] = useState<string | null>(null);
  return (
    <PendingSection title="Posibles personas repetidas" count={items.length}>
      <Text size="sm" c="dimmed" mb="sm">
        Cuentas con el mismo nombre, apellidos y fecha de nacimiento (por ejemplo, el mismo hijo creado por dos tutores).
        Si son la misma persona, deja una (añade el otro tutor en su ficha) y borra la otra desde su ficha.
      </Text>
      {dismiss.isError && <Alert color="red">{errorMessage(dismiss.error)}</Alert>}
      <Stack gap="sm">
        {items.map((group) => {
          const ids = group.people.map((p) => p.accountId);
          const key = ids.join(",");
          return (
            <Card key={key} withBorder padding="sm">
              <Group justify="space-between" align="flex-start">
                <div>
                  <List size="sm">
                    {group.people.map((p) => (
                      <List.Item key={p.accountId}>
                        <PersonLink person={p} />
                      </List.Item>
                    ))}
                  </List>
                  {group.age != null && (
                    <Text size="xs" c="dimmed">
                      {group.age} años
                    </Text>
                  )}
                </div>
                {confirming === key ? (
                  <Group gap="xs">
                    <Button
                      size="xs"
                      loading={dismiss.isPending}
                      onClick={() => dismiss.mutate(ids, { onSuccess: () => setConfirming(null) })}
                    >
                      Sí, son personas distintas
                    </Button>
                    <Button size="xs" variant="default" onClick={() => setConfirming(null)}>
                      Cancelar
                    </Button>
                  </Group>
                ) : (
                  <Button size="xs" variant="default" onClick={() => setConfirming(key)}>
                    No es la misma persona
                  </Button>
                )}
              </Group>
            </Card>
          );
        })}
      </Stack>
    </PendingSection>
  );
}

function AdultWards({ items }: { items: Pendings["adultWardsWithoutAccess"] }) {
  return (
    <PendingSection title="Mayores de 18 sin acceso propio" count={items.length}>
      <Text size="sm" c="dimmed" mb="sm">
        Cuentas tuteladas que ya son mayores de edad y todavía no pueden entrar solas. Sus tutores deben darles acceso
        propio (Mi cuenta &gt; Hijos y tutores); ya se les avisó por correo al cumplir los 18.
      </Text>
      <Table.ScrollContainer minWidth={520}>
        <Table>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Persona</Table.Th>
              <Table.Th>Edad</Table.Th>
              <Table.Th>Tutores</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {items.map((w) => (
              <Table.Tr key={w.person.accountId}>
                <Table.Td>
                  <PersonLink person={w.person} />
                </Table.Td>
                <Table.Td>{w.age}</Table.Td>
                <Table.Td>
                  {w.guardians.length === 0
                    ? "—"
                    : w.guardians.map((g, i) => (
                        <span key={g.accountId}>
                          {i > 0 && ", "}
                          <PersonLink person={g} />
                        </span>
                      ))}
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </PendingSection>
  );
}

function AccountPendings() {
  const pendings = usePendings();
  if (pendings.isPending) return <Loading />;
  if (pendings.isError)
    return <ErrorNotice error={pendings.error} onRetry={() => void pendings.refetch()} />;
  return (
    <>
      <WcaConflicts items={pendings.data.wcaConflicts} />
      <Duplicates items={pendings.data.possibleDuplicates} />
      <AdultWards items={pendings.data.adultWardsWithoutAccess} />
    </>
  );
}

export function HomePage({ me }: { me: Me }) {
  const isBoard = me.roles.includes("board");
  return (
    <Stack>
      <Title order={2}>Inicio</Title>
      {isBoard ? (
        <>
          <Cards />
          <Title order={2} size="h3">
            Pendientes
          </Title>
          <DeletionRequests />
          <FamilyRequests />
          <AccountPendings />
        </>
      ) : (
        <Alert color="blue" role="status">
          Tu rol no da acceso a datos de socios. Puedes gestionar las{" "}
          <Anchor component={Link} to="/galerias">
            galerías
          </Anchor>
          .
        </Alert>
      )}
    </Stack>
  );
}
