import { useState } from "react";
import {
  Alert,
  Button,
  Code,
  Group,
  Modal,
  Stack,
  Table,
  Text,
  TextInput,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import {
  useExportLegalRecords,
  useLegalRecords,
  useRevealLegalRecord,
  type LegalRecordItem,
} from "../api/legal";
import { ErrorNotice, Loading } from "../components/common";
import { saveBlob } from "../lib/download";
import { errorMessage } from "../lib/errors";
import { formatDate, formatDateTime } from "../lib/format";

const REASON_MIN = 3;

function reasonOk(reason: string): boolean {
  const length = reason.trim().length;
  return length >= REASON_MIN && length <= 200;
}

/** Asks the reason, then shows the decrypted record. */
function RevealModal({
  item,
  onClose,
}: {
  item: LegalRecordItem | null;
  onClose: () => void;
}) {
  const reveal = useRevealLegalRecord();
  const [reason, setReason] = useState("");

  return (
    <Modal
      opened={item !== null}
      onClose={onClose}
      title="Ver registro legal"
      size="lg"
      centered
    >
      {reveal.data ? (
        <Stack>
          <Code block style={{ whiteSpace: "pre-wrap" }}>
            {JSON.stringify(reveal.data.record, null, 2)}
          </Code>
          <Text size="xs" c="dimmed">
            Se ha registrado que has consultado este registro y el motivo.
          </Text>
        </Stack>
      ) : (
        <Stack>
          <Text size="sm">
            El contenido está cifrado. Indica por qué lo necesitas: el motivo
            queda en el registro de auditoría.
          </Text>
          <TextInput
            label="Motivo"
            value={reason}
            maxLength={200}
            onChange={(e) => setReason(e.currentTarget.value)}
          />
          {reveal.isError ? (
            <Alert color="red">{errorMessage(reveal.error)}</Alert>
          ) : null}
          <Group justify="flex-end">
            <Button variant="default" onClick={onClose}>
              Cancelar
            </Button>
            <Button
              disabled={!reasonOk(reason) || !item}
              loading={reveal.isPending}
              onClick={() =>
                item && reveal.mutate({ id: item.id, reason: reason.trim() })
              }
            >
              Ver
            </Button>
          </Group>
        </Stack>
      )}
    </Modal>
  );
}

/**
 * "Registros legales" (B12): what the law requires to keep after an account is erased (membership book, payments with the
 * payer, consents), encrypted for at most 6 years. The list shows no content; reading one or exporting them all for an
 * auditor asks a reason and a recent sign-in.
 */
export function LegalRecordsPage() {
  const records = useLegalRecords();
  const exporter = useExportLegalRecords();
  const [selected, setSelected] = useState<LegalRecordItem | null>(null);
  const [exportReason, setExportReason] = useState("");

  const exportAll = () =>
    exporter.mutate(exportReason.trim(), {
      onSuccess: ({ blob, filename }) => {
        saveBlob(blob, filename ?? "registros-legales.json");
        setExportReason("");
        notifications.show({
          color: "green",
          message: "Registros legales descargados.",
        });
      },
    });

  return (
    <Stack>
      <Title order={2}>Registros legales</Title>
      <Text size="sm" c="dimmed">
        Cuando se borra una cuenta, lo que la ley obliga a conservar (nombre,
        NIF y fechas de socio, pagos con los datos de quien pagó y los
        consentimientos) se guarda aquí cifrado y se borra solo 6 años después
        del último dato. Ver o exportar pide un motivo y confirmar tu identidad,
        y queda registrado.
      </Text>

      <Stack gap="xs" maw={560}>
        <Title order={3}>Exportar para un auditor</Title>
        <Group align="flex-end">
          <TextInput
            label="Motivo"
            placeholder="Por ejemplo: requerimiento de la Agencia Tributaria"
            value={exportReason}
            maxLength={200}
            onChange={(e) => setExportReason(e.currentTarget.value)}
            style={{ flex: 1 }}
          />
          <Button
            disabled={!reasonOk(exportReason)}
            loading={exporter.isPending}
            onClick={exportAll}
          >
            Exportar todos (JSON)
          </Button>
        </Group>
        {exporter.isError ? (
          <Alert color="red">{errorMessage(exporter.error)}</Alert>
        ) : null}
      </Stack>

      {records.isPending ? <Loading /> : null}
      {records.isError ? <ErrorNotice error={records.error} /> : null}
      {records.data && records.data.length === 0 ? (
        <Text>No hay registros legales guardados.</Text>
      ) : null}
      {records.data && records.data.length > 0 ? (
        <Table striped>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Fecha del borrado</Table.Th>
              <Table.Th>Cuenta</Table.Th>
              <Table.Th>Se borra el</Table.Th>
              <Table.Th />
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {records.data.map((r) => (
              <Table.Tr key={r.id}>
                <Table.Td>{formatDateTime(r.createdAt)}</Table.Td>
                <Table.Td>
                  <Code>{r.entityId}</Code>
                </Table.Td>
                <Table.Td>{formatDate(r.keepUntil)}</Table.Td>
                <Table.Td>
                  <Button
                    size="xs"
                    variant="light"
                    onClick={() => setSelected(r)}
                  >
                    Ver…
                  </Button>
                </Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      ) : null}

      <RevealModal
        key={selected?.id ?? "none"}
        item={selected}
        onClose={() => setSelected(null)}
      />
    </Stack>
  );
}
