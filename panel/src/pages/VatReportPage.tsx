import { useState } from "react";
import {
  Alert,
  Button,
  Card,
  Checkbox,
  Group,
  NativeSelect,
  Stack,
  Table,
  Text,
  Textarea,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { useVatExport, useVatReport, type VatReport } from "../api/reports";
import { useDriveExportEnabled, useSaveVatToDrive } from "../api/drive";
import { DriveSavedNotice } from "../components/DriveSavedNotice";
import { ErrorNotice, Loading } from "../components/common";
import { saveBlob } from "../lib/download";
import { errorMessage } from "../lib/errors";
import { formatDate, formatMoney } from "../lib/format";
import {
  defaultPeriod,
  kindLabel,
  percent,
  periodLabel,
  reportYears,
  rowTypeLabel,
  sourceLabel,
} from "../lib/vat";

const QUARTERS = [
  { value: "", label: "Año completo" },
  { value: "1", label: "1.er trimestre" },
  { value: "2", label: "2.º trimestre" },
  { value: "3", label: "3.er trimestre" },
  { value: "4", label: "4.º trimestre" },
];

export function VatReportPage() {
  const initial = defaultPeriod(new Date());
  const [year, setYear] = useState(initial.year);
  const [quarter, setQuarter] = useState<number | null>(initial.quarter);
  const report = useVatReport(year, quarter);

  return (
    <Stack>
      <Title order={2}>Informe de IVA</Title>
      <Text size="sm" c="dimmed">
        Cobros y reembolsos del periodo (calendario de Madrid) con base imponible, IVA, comisión de Stripe y neto. Los
        reembolsos cuentan en el periodo en que se hicieron. Los pagos fallidos no aparecen.
      </Text>
      <Group align="end">
        <NativeSelect
          label="Año"
          value={String(year)}
          onChange={(e) => setYear(Number(e.currentTarget.value))}
          data={reportYears(new Date()).map((y) => String(y))}
        />
        <NativeSelect
          label="Periodo"
          value={quarter ? String(quarter) : ""}
          onChange={(e) => setQuarter(e.currentTarget.value ? Number(e.currentTarget.value) : null)}
          data={QUARTERS}
        />
      </Group>
      {report.isPending ? (
        <Loading />
      ) : report.isError ? (
        <ErrorNotice error={report.error} onRetry={() => void report.refetch()} />
      ) : (
        <>
          <Totals report={report.data} />
          <ExportCard year={year} quarter={quarter} />
          <Rows report={report.data} />
        </>
      )}
    </Stack>
  );
}

function Totals({ report }: { report: VatReport }) {
  return (
    <Card withBorder data-testid="vat-totals">
      <Title order={3} size="h4" mb="xs">
        Totales
      </Title>
      <Text size="sm" c="dimmed" mb="sm">
        Tipo de IVA configurado: {percent(report.configuredVatRate)} (se usa cuando Stripe no calculó el impuesto).
      </Text>
      <Table.ScrollContainer minWidth={640}>
        <Table>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Periodo</Table.Th>
              <Table.Th>Cobros</Table.Th>
              <Table.Th>Reembolsos</Table.Th>
              <Table.Th>Importe</Table.Th>
              <Table.Th>Base imponible</Table.Th>
              <Table.Th>IVA</Table.Th>
              <Table.Th>Comisión Stripe</Table.Th>
              <Table.Th>Neto</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {report.totals.map((t) => (
              <Table.Tr key={t.period} fw={t.period === "total" ? 700 : undefined}>
                <Table.Td>{periodLabel(t.period)}</Table.Td>
                <Table.Td>{t.charges}</Table.Td>
                <Table.Td>{t.refunds}</Table.Td>
                <Table.Td>{formatMoney(t.gross)}</Table.Td>
                <Table.Td>{formatMoney(t.base)}</Table.Td>
                <Table.Td>{formatMoney(t.vat)}</Table.Td>
                <Table.Td>{formatMoney(t.stripeFee)}</Table.Td>
                <Table.Td>{formatMoney(t.net)}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}

function ExportCard({ year, quarter }: { year: number; quarter: number | null }) {
  const mutation = useVatExport();
  const drive = useSaveVatToDrive();
  const driveEnabled = useDriveExportEnabled();
  const [format, setFormat] = useState("xlsx");
  const [includeNif, setIncludeNif] = useState(false);
  const [reason, setReason] = useState("");

  const body = { year, quarter, format, includeNif, ...(includeNif ? { reason } : {}) };

  const saveToDrive = () => {
    mutation.reset();
    drive.mutate(body);
  };

  const download = () => {
    drive.reset();
    mutation.mutate(
      body,
      {
        onSuccess: ({ blob, filename }) => {
          saveBlob(blob, filename ?? `informe-iva-${year}.${format}`);
          notifications.show({ color: "green", message: "Informe descargado." });
        },
      },
    );
  };

  return (
    <Card withBorder>
      <Title order={3} size="h4" mb="xs">
        Descargar
      </Title>
      <Stack maw={480}>
        <NativeSelect
          label="Formato"
          value={format}
          onChange={(e) => setFormat(e.currentTarget.value)}
          data={[
            { value: "xlsx", label: "Excel (.xlsx)" },
            { value: "csv", label: "CSV" },
          ]}
        />
        <Checkbox
          label="Incluir el NIF del pagador"
          checked={includeNif}
          onChange={(e) => setIncludeNif(e.currentTarget.checked)}
        />
        {includeNif ? (
          <Textarea
            label="Motivo"
            description="Obligatorio para incluir el NIF. Queda registrado."
            autosize
            minRows={2}
            value={reason}
            onChange={(e) => setReason(e.currentTarget.value)}
          />
        ) : null}
        {mutation.isError ? (
          <Alert color="red" role="alert">
            {errorMessage(mutation.error)}
          </Alert>
        ) : null}
        {drive.isError ? (
          <Alert color="red" role="alert">
            {errorMessage(drive.error)}
          </Alert>
        ) : null}
        {drive.data ? <DriveSavedNotice saved={drive.data} /> : null}
        <Group>
          <Button onClick={download} loading={mutation.isPending}>
            Descargar
          </Button>
          {driveEnabled ? (
            <Button variant="light" onClick={saveToDrive} loading={drive.isPending}>
              Guardar en Drive
            </Button>
          ) : null}
        </Group>
      </Stack>
    </Card>
  );
}

function Rows({ report }: { report: VatReport }) {
  if (report.rows.length === 0) return <Text c="dimmed">No hay movimientos en este periodo.</Text>;
  return (
    <Card withBorder>
      <Title order={3} size="h4" mb="xs">
        Movimientos ({report.rows.length})
      </Title>
      <Table.ScrollContainer minWidth={960}>
        <Table striped>
          <Table.Thead>
            <Table.Tr>
              <Table.Th>Fecha</Table.Th>
              <Table.Th>Tipo</Table.Th>
              <Table.Th>Concepto</Table.Th>
              <Table.Th>Origen</Table.Th>
              <Table.Th>Recibo</Table.Th>
              <Table.Th>Pagador</Table.Th>
              <Table.Th>Socio</Table.Th>
              <Table.Th>Importe</Table.Th>
              <Table.Th>Base</Table.Th>
              <Table.Th>IVA</Table.Th>
              <Table.Th>Comisión</Table.Th>
              <Table.Th>Neto</Table.Th>
            </Table.Tr>
          </Table.Thead>
          <Table.Tbody>
            {report.rows.map((r) => (
              <Table.Tr key={`${r.paymentId}-${r.type}`}>
                <Table.Td>{formatDate(r.date)}</Table.Td>
                <Table.Td>{rowTypeLabel(r.type)}</Table.Td>
                <Table.Td>{kindLabel(r.kind)}</Table.Td>
                <Table.Td>{sourceLabel(r.source, r.method)}</Table.Td>
                <Table.Td>{r.receipt ?? "—"}</Table.Td>
                <Table.Td>{r.payerName ?? "—"}</Table.Td>
                <Table.Td>{r.memberName ?? "—"}</Table.Td>
                <Table.Td>{formatMoney(r.gross)}</Table.Td>
                <Table.Td>{formatMoney(r.base)}</Table.Td>
                <Table.Td>
                  {formatMoney(r.vat)} ({percent(r.vatRate)})
                </Table.Td>
                <Table.Td>{formatMoney(r.stripeFee)}</Table.Td>
                <Table.Td>{formatMoney(r.net)}</Table.Td>
              </Table.Tr>
            ))}
          </Table.Tbody>
        </Table>
      </Table.ScrollContainer>
    </Card>
  );
}
