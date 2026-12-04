import {
  Alert,
  Anchor,
  Badge,
  Card,
  Group,
  SimpleGrid,
  Stack,
  Table,
  Tabs,
  Text,
  Title,
} from "@mantine/core";
import { useRevealMember } from "../../api/client";
import type { MemberFile } from "../../api/types";
import { SensitiveField } from "../../components/SensitiveField";
import {
  consentLabel,
  formatDate,
  formatDateTime,
  formatMoney,
  methodLabel,
  originLabel,
  stateLabel,
} from "../../lib/format";
import { MemberActions } from "./MemberActions";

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

function Summary({ file }: { file: MemberFile }) {
  return (
    <SimpleGrid cols={{ base: 1, sm: 2, md: 3 }}>
      <Item label="Estado">
        <Badge variant="light">{stateLabel(file.state)}</Badge>
        {file.terminationScheduled ? (
          <Badge color="orange" ml="xs" variant="light">
            baja programada
          </Badge>
        ) : null}
      </Item>
      <Item label="Socio desde (histórico)">
        {formatDate(file.historicalSince ?? file.firstPeriodStart)}
        {file.historicalSinceReason ? (
          <Text size="xs" c="dimmed">
            Motivo: {file.historicalSinceReason}
          </Text>
        ) : null}
      </Item>
      <Item label="Origen">{file.source ? originLabel(file.source) : "—"}</Item>
      <Item label="Nivel">{file.level ?? "—"}</Item>
      <Item label="Suscripción">
        {file.subscription
          ? `${file.subscription.status}${file.subscription.cancelAtPeriodEnd ? ", se cancela al terminar el periodo" : ""}`
          : "Sin suscripción"}
        {file.subscription?.currentPeriodEnd ? (
          <Text size="xs" c="dimmed">
            Periodo actual hasta{" "}
            {formatDate(file.subscription.currentPeriodEnd)}
          </Text>
        ) : null}
      </Item>
    </SimpleGrid>
  );
}

function Periods({ file }: { file: MemberFile }) {
  return (
    <Stack gap="lg">
      <Table.ScrollContainer minWidth={640}>
        <Table striped>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Inicio</Table.Th>
              <Table.Th>Fin</Table.Th>
              <Table.Th>Causa</Table.Th>
              <Table.Th>Cierre</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {file.periods.map((p) => (
              <Table.Tr key={p.id}>
                <Table.Td>{formatDate(p.startsAt)}</Table.Td>
                <Table.Td>{formatDate(p.endsAt)}</Table.Td>
                <Table.Td>{p.cause}</Table.Td>
                <Table.Td>
                  {p.closedAt
                    ? `${formatDate(p.closedAt)}${p.endCause ? ` (${p.endCause})` : ""}${p.endReason ? `: ${p.endReason}` : ""}`
                    : "—"}
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      <Table.ScrollContainer minWidth={760}>
        <Table striped>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Fecha</Table.Th>
              <Table.Th>Importe</Table.Th>
              <Table.Th>Comisión</Table.Th>
              <Table.Th>Neto</Table.Th>
              <Table.Th>Estado</Table.Th>
              <Table.Th>Devuelto</Table.Th>
              <Table.Th>Origen</Table.Th>
              <Table.Th>Recibo</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {file.payments.map((p) => (
              <Table.Tr key={p.id}>
                <Table.Td>{formatDate(p.paidAt)}</Table.Td>
                <Table.Td>{formatMoney(p.amount)}</Table.Td>
                <Table.Td>{formatMoney(p.fee)}</Table.Td>
                <Table.Td>{formatMoney(p.net)}</Table.Td>
                <Table.Td>{p.status}</Table.Td>
                <Table.Td>
                  {p.refundedAmount > 0 ? formatMoney(p.refundedAmount) : "—"}
                </Table.Td>
                <Table.Td>
                  {originLabel(p.source)}
                  {p.method ? ` (${methodLabel(p.method)})` : ""}
                </Table.Td>
                <Table.Td>
                  {p.receiptUrl && p.receiptUrl.startsWith("https://") ? (
                    <Anchor
                      href={p.receiptUrl}
                      target="_blank"
                      rel="noopener noreferrer"
                    >
                      Ver
                    </Anchor>
                  ) : (
                    "—"
                  )}
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
      {file.periods.length === 0 && file.payments.length === 0 ? (
        <Text c="dimmed">Sin periodos ni pagos.</Text>
      ) : null}
    </Stack>
  );
}

function Consents({ file }: { file: MemberFile }) {
  const rows = (items: MemberFile["consents"]["current"]) => (
    <Table.ScrollContainer minWidth={560}>
      <Table striped>
        <Table.Thead>
          <Table.Tr>
            <Table.Th>Consentimiento</Table.Th>
            <Table.Th>Estado</Table.Th>
            <Table.Th>Versión del texto</Table.Th>
            <Table.Th>Fecha</Table.Th>
            <Table.Th>Dado por</Table.Th>
          </Table.Tr>
        </Table.Thead>
        <Table.Tbody>
          {items.map((c, i) => (
            <Table.Tr key={`${c.type}-${c.givenAt}-${i}`}>
              <Table.Td>{consentLabel(c.type)}</Table.Td>
              <Table.Td>{c.granted ? "Concedido" : "Retirado"}</Table.Td>
              <Table.Td>{c.textVersion}</Table.Td>
              <Table.Td>{formatDateTime(c.givenAt)}</Table.Td>
              <Table.Td>
                {c.givenByGuardian ? "Tutor/a" : "La persona"}
              </Table.Td>
            </Table.Tr>
          ))}
        </Table.Tbody>
      </Table>
    </Table.ScrollContainer>
  );
  return (
    <Stack>
      <Title order={5}>Vigentes</Title>
      {file.consents.current.length ? (
        rows(file.consents.current)
      ) : (
        <Text c="dimmed">Sin consentimientos.</Text>
      )}
      <Title order={5}>Historial</Title>
      {file.consents.history.length ? (
        rows(file.consents.history)
      ) : (
        <Text c="dimmed">Sin historial.</Text>
      )}
    </Stack>
  );
}

function Sensitive({
  accountId,
  file,
}: {
  accountId: string;
  file: MemberFile;
}) {
  const reveal = useRevealMember(accountId);
  const fetchField = async (
    field: "nif" | "phone" | "guardian",
    reason: string,
  ) => reveal.mutateAsync({ fields: [field], reason });
  return (
    <Stack gap="xs">
      <SensitiveField
        label="NIF"
        available={file.hasNif}
        reveal={async (reason) => (await fetchField("nif", reason)).nif}
      />
      <SensitiveField
        label="Teléfono"
        available={file.hasPhone}
        reveal={async (reason) => (await fetchField("phone", reason)).phone}
      />
      <SensitiveField
        label="Tutor/a legal"
        available={file.hasGuardian}
        reveal={async (reason) => {
          const g = (await fetchField("guardian", reason)).guardian;
          if (!g) return null;
          return [g.name, g.nif, g.email, g.phone].filter(Boolean).join(" · ");
        }}
      />
    </Stack>
  );
}

export function MembershipSection({
  accountId,
  file,
}: {
  accountId: string;
  file: MemberFile | null;
}) {
  if (file === null) {
    return (
      <Stack>
        <Alert color="blue" role="status">
          Esta persona no tiene historial de socio. Puedes darla de alta
          manualmente.
        </Alert>
        <MemberActions accountId={accountId} file={null} />
      </Stack>
    );
  }
  return (
    <Card withBorder>
      <Stack>
        <Group justify="space-between">
          <Title order={3}>Membresía</Title>
        </Group>
        <Summary file={file} />
        <Sensitive accountId={accountId} file={file} />
        <Tabs defaultValue="periods" keepMounted={false}>
          <Tabs.List>
            <Tabs.Tab value="periods">Periodos y pagos</Tabs.Tab>
            <Tabs.Tab value="consents">Consentimientos</Tabs.Tab>
            <Tabs.Tab value="actions">Acciones</Tabs.Tab>
          </Tabs.List>
          <Tabs.Panel value="periods" pt="md">
            <Periods file={file} />
          </Tabs.Panel>
          <Tabs.Panel value="consents" pt="md">
            <Consents file={file} />
          </Tabs.Panel>
          <Tabs.Panel value="actions" pt="md">
            <MemberActions accountId={accountId} file={file} />
          </Tabs.Panel>
        </Tabs>
      </Stack>
    </Card>
  );
}
