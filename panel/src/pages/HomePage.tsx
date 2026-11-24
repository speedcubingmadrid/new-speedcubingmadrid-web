import { Alert, Card, SimpleGrid, Stack, Text, Title } from "@mantine/core";
import { useDashboard } from "../api/client";
import type { Dashboard, Me } from "../api/types";
import { ErrorNotice, Loading } from "../components/common";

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

export function HomePage({ me }: { me: Me }) {
  const isBoard = me.roles.includes("board");
  return (
    <Stack>
      <Title order={2}>Inicio</Title>
      {isBoard ? (
        <Cards />
      ) : (
        <Alert color="blue" role="status">
          Tu rol no da acceso a datos de socios. De momento no hay nada más que
          ver aquí.
        </Alert>
      )}
    </Stack>
  );
}
