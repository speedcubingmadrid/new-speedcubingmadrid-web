import { zodResolver } from "@hookform/resolvers/zod";
import { Controller, useForm, useWatch } from "react-hook-form";
import {
  Alert,
  Button,
  Checkbox,
  Group,
  NativeSelect,
  Stack,
  Text,
  Textarea,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { useExport } from "../api/client";
import { useDriveExportEnabled, useSaveMembersToDrive } from "../api/drive";
import { DriveSavedNotice } from "../components/DriveSavedNotice";
import { saveBlob } from "../lib/download";
import { errorMessage } from "../lib/errors";
import { EXPORT_COLUMNS, exportSchema, type ExportForm } from "../lib/schemas";

export function ExportPage() {
  const mutation = useExport();
  const drive = useSaveMembersToDrive();
  const driveEnabled = useDriveExportEnabled();
  const {
    register,
    control,
    handleSubmit,
    formState: { errors },
  } = useForm<ExportForm>({
    resolver: zodResolver(exportSchema),
    defaultValues: {
      format: "xlsx",
      columns: EXPORT_COLUMNS.filter((c) => !c.sensitive).map((c) => c.value),
      includeSensitive: false,
      reason: "",
    },
  });
  const includeSensitive = useWatch({ control, name: "includeSensitive" });

  const bodyOf = (values: ExportForm) => ({
    format: values.format,
    columns: values.columns,
    includeSensitive: values.includeSensitive,
    ...(values.includeSensitive ? { reason: values.reason } : {}),
  });

  const saveToDrive = handleSubmit((values) => {
    mutation.reset();
    drive.mutate(bodyOf(values));
  });

  const submit = handleSubmit((values) => {
    drive.reset();
    mutation.mutate(
      bodyOf(values),
      {
        onSuccess: ({ blob, filename }) => {
          saveBlob(blob, filename ?? `socios.${values.format}`);
          notifications.show({
            color: "green",
            message: "Exportación descargada.",
          });
        },
      },
    );
  });

  return (
    <Stack maw={560}>
      <Title order={2}>Exportar socios</Title>
      <Text size="sm" c="dimmed">
        Descarga la lista de socios. El archivo incluye quién lo ha generado y
        cuándo. Las columnas sensibles quedan registradas con el motivo.
      </Text>
      <form onSubmit={(e) => void submit(e)} noValidate>
        <Stack>
          <NativeSelect
            label="Formato"
            data={[
              { value: "xlsx", label: "Excel (.xlsx)" },
              { value: "csv", label: "CSV" },
            ]}
            {...register("format")}
          />
          <Controller
            control={control}
            name="columns"
            render={({ field }) => (
              <Checkbox.Group
                label="Columnas"
                value={field.value}
                onChange={field.onChange}
                error={errors.columns?.message}
              >
                <Stack gap="xs" mt="xs">
                  {EXPORT_COLUMNS.map((c) => (
                    <Checkbox
                      key={c.value}
                      value={c.value}
                      label={c.sensitive ? `${c.label} (sensible)` : c.label}
                    />
                  ))}
                </Stack>
              </Checkbox.Group>
            )}
          />
          <Checkbox
            label="Incluir datos sensibles"
            {...register("includeSensitive")}
          />
          {includeSensitive ? (
            <Textarea
              label="Motivo"
              description="Obligatorio para datos sensibles. Queda registrado."
              autosize
              minRows={2}
              error={errors.reason?.message}
              {...register("reason")}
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
            <Button type="submit" loading={mutation.isPending}>
              Descargar
            </Button>
            {driveEnabled ? (
              <Button variant="light" loading={drive.isPending} onClick={() => void saveToDrive()}>
                Guardar en Drive
              </Button>
            ) : null}
          </Group>
        </Stack>
      </form>
    </Stack>
  );
}
