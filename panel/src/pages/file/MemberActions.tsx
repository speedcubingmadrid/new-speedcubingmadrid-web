import { useState } from "react";
import { zodResolver } from "@hookform/resolvers/zod";
import { useForm, useWatch } from "react-hook-form";
import {
  Alert,
  Button,
  Card,
  Checkbox,
  Group,
  NativeSelect,
  SimpleGrid,
  Stack,
  Text,
  Textarea,
  TextInput,
  Title,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import {
  useHistoricalSince,
  useManualMembership,
  useResendWelcome,
  useTerminate,
} from "../../api/client";
import type { MemberFile } from "../../api/types";
import { ConfirmDialog } from "../../components/dialogs";
import { errorMessage } from "../../lib/errors";
import { formatDate } from "../../lib/format";
import {
  historicalSinceSchema,
  manualMembershipSchema,
  parseAmount,
  terminateSchema,
  type HistoricalSinceForm,
  type ManualMembershipForm,
  type TerminateForm,
} from "../../lib/schemas";

function today(): string {
  const now = new Date();
  const pad = (n: number) => String(n).padStart(2, "0");
  return `${now.getFullYear()}-${pad(now.getMonth() + 1)}-${pad(now.getDate())}`;
}

function ErrorAlert({ error }: { error: unknown }) {
  return (
    <Alert color="red" role="alert">
      {errorMessage(error)}
    </Alert>
  );
}

function HistoricalSinceForm({
  accountId,
  file,
}: {
  accountId: string;
  file: MemberFile;
}) {
  const mutation = useHistoricalSince(accountId);
  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<HistoricalSinceForm>({
    resolver: zodResolver(historicalSinceSchema),
    defaultValues: {
      date: file.historicalSince ?? file.firstPeriodStart ?? "",
      reason: "",
    },
  });

  return (
    <Card withBorder>
      <form
        noValidate
        onSubmit={(e) =>
          void handleSubmit((values) =>
            mutation.mutate(
              { ...values, version: file.version },
              {
                onSuccess: () => {
                  notifications.show({
                    color: "green",
                    message: "Fecha histórica actualizada.",
                  });
                  reset(values);
                },
              },
            ),
          )(e)
        }
      >
        <Stack>
          <Title order={5}>Socio desde (fecha histórica)</Title>
          <Text size="sm" c="dimmed">
            Solo cambia la fecha mostrada de antigüedad, no los periodos
            pagados. Actual:{" "}
            {formatDate(file.historicalSince ?? file.firstPeriodStart)}.
          </Text>
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <TextInput
              label="Fecha"
              type="date"
              error={errors.date?.message}
              {...register("date")}
            />
            <TextInput
              label="Motivo"
              error={errors.reason?.message}
              {...register("reason")}
            />
          </SimpleGrid>
          {mutation.isError ? <ErrorAlert error={mutation.error} /> : null}
          <Group>
            <Button type="submit" loading={mutation.isPending}>
              Guardar fecha
            </Button>
          </Group>
        </Stack>
      </form>
    </Card>
  );
}

function ManualMembershipForm({ accountId }: { accountId: string }) {
  const mutation = useManualMembership(accountId);
  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<ManualMembershipForm>({
    resolver: zodResolver(manualMembershipSchema),
    defaultValues: {
      paidOn: today(),
      amount: "10",
      method: "cash",
      note: "",
      sendWelcome: false,
    },
  });

  return (
    <Card withBorder>
      <form
        noValidate
        onSubmit={(e) =>
          void handleSubmit((values) =>
            mutation.mutate(
              {
                paidOn: values.paidOn,
                amount: parseAmount(values.amount),
                method: values.method,
                ...(values.note ? { note: values.note } : {}),
                sendWelcome: values.sendWelcome,
              },
              {
                onSuccess: () => {
                  notifications.show({
                    color: "green",
                    message: "Alta manual registrada.",
                  });
                  reset();
                },
              },
            ),
          )(e)
        }
      >
        <Stack>
          <Title order={5}>Alta manual</Title>
          <Text size="sm" c="dimmed">
            Registra un pago recibido fuera de Stripe y abre un periodo de 12
            meses.
          </Text>
          <SimpleGrid cols={{ base: 1, sm: 3 }}>
            <TextInput
              label="Fecha de pago"
              type="date"
              error={errors.paidOn?.message}
              {...register("paidOn")}
            />
            <TextInput
              label="Importe (€)"
              inputMode="decimal"
              error={errors.amount?.message}
              {...register("amount")}
            />
            <NativeSelect
              label="Método"
              data={[
                { value: "cash", label: "Efectivo" },
                { value: "transfer", label: "Transferencia" },
                { value: "bizum", label: "Bizum" },
              ]}
              error={errors.method?.message}
              {...register("method")}
            />
          </SimpleGrid>
          <Textarea
            label="Nota (opcional)"
            autosize
            minRows={1}
            error={errors.note?.message}
            {...register("note")}
          />
          <Checkbox
            label="Enviar correo de bienvenida"
            {...register("sendWelcome")}
          />
          {mutation.isError ? <ErrorAlert error={mutation.error} /> : null}
          <Group>
            <Button type="submit" loading={mutation.isPending}>
              Registrar alta
            </Button>
          </Group>
        </Stack>
      </form>
    </Card>
  );
}

function TerminateSection({
  accountId,
  file,
}: {
  accountId: string;
  file: MemberFile;
}) {
  const mutation = useTerminate(accountId);
  const [pending, setPending] = useState<TerminateForm | null>(null);
  const hasSubscription = file.subscription !== null;
  const {
    register,
    handleSubmit,
    control,
    reset,
    formState: { errors },
  } = useForm<TerminateForm>({
    resolver: zodResolver(terminateSchema),
    defaultValues: {
      effective: "period_end",
      stripeAction: hasSubscription ? "cancel" : "none",
      reason: "",
      sendEmail: false,
    },
  });
  const effective = useWatch({ control, name: "effective" });

  const confirm = () => {
    if (!pending) return;
    mutation.mutate(pending, {
      onSuccess: () => {
        notifications.show({ color: "green", message: "Baja registrada." });
        setPending(null);
        reset();
      },
      onError: () => setPending(null),
    });
  };

  return (
    <Card withBorder>
      <form
        noValidate
        onSubmit={(e) => void handleSubmit((values) => setPending(values))(e)}
      >
        <Stack>
          <Title order={5}>Baja manual</Title>
          <Text size="sm" c="dimmed">
            Al final del periodo la persona sigue siendo socia hasta que
            termine; la baja inmediata cierra el periodo ahora.
          </Text>
          <SimpleGrid cols={{ base: 1, sm: 2 }}>
            <NativeSelect
              label="Cuándo"
              data={[
                { value: "period_end", label: "Al final del periodo" },
                { value: "immediate", label: "Inmediata" },
              ]}
              {...register("effective")}
            />
            <NativeSelect
              label="Suscripción de Stripe"
              disabled={!hasSubscription}
              data={[
                { value: "cancel", label: "Cancelarla" },
                { value: "none", label: "No tocarla" },
              ]}
              {...register("stripeAction")}
            />
          </SimpleGrid>
          <TextInput
            label="Motivo"
            error={errors.reason?.message}
            {...register("reason")}
          />
          <Checkbox
            label="Avisar a la persona por correo"
            {...register("sendEmail")}
          />
          {mutation.isError ? <ErrorAlert error={mutation.error} /> : null}
          <Group>
            <Button type="submit" color="red" variant="light">
              Dar de baja
            </Button>
          </Group>
        </Stack>
      </form>
      <ConfirmDialog
        opened={pending !== null}
        title="Confirmar baja"
        message={
          effective === "immediate"
            ? "La baja será inmediata: el periodo actual se cierra ahora y la persona deja de ser socia. ¿Continuar?"
            : "La persona seguirá siendo socia hasta el final del periodo actual y no se renovará. ¿Continuar?"
        }
        confirmLabel="Dar de baja"
        danger
        loading={mutation.isPending}
        onConfirm={confirm}
        onClose={() => setPending(null)}
      />
    </Card>
  );
}

function ResendWelcome({ accountId }: { accountId: string }) {
  const mutation = useResendWelcome(accountId);
  return (
    <Card withBorder>
      <Stack>
        <Title order={5}>Correo de bienvenida</Title>
        {mutation.isError ? <ErrorAlert error={mutation.error} /> : null}
        <Group>
          <Button
            variant="light"
            loading={mutation.isPending}
            onClick={() =>
              mutation.mutate(undefined, {
                onSuccess: () =>
                  notifications.show({
                    color: "green",
                    message: "Correo de bienvenida en cola.",
                  }),
              })
            }
          >
            Reenviar bienvenida
          </Button>
        </Group>
      </Stack>
    </Card>
  );
}

export function MemberActions({
  accountId,
  file,
}: {
  accountId: string;
  file: MemberFile | null;
}) {
  return (
    <Stack>
      {file ? <HistoricalSinceForm accountId={accountId} file={file} /> : null}
      <ManualMembershipForm accountId={accountId} />
      {file ? <TerminateSection accountId={accountId} file={file} /> : null}
      {file ? <ResendWelcome accountId={accountId} /> : null}
    </Stack>
  );
}
