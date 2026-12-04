import { useState } from 'react';
import { Alert, Button, Group, Modal, Stack, Text, Textarea, TextInput } from '@mantine/core';
import { zodResolver } from '@hookform/resolvers/zod';
import { useForm } from 'react-hook-form';
import { reasonFormSchema, type ReasonForm } from '../lib/schemas';
import { usernameMatches } from '../lib/security';

interface ConfirmDialogProps {
  opened: boolean;
  title: string;
  message: string;
  confirmLabel: string;
  danger?: boolean;
  loading?: boolean;
  onConfirm: () => void;
  onClose: () => void;
}

export function ConfirmDialog({
  opened,
  title,
  message,
  confirmLabel,
  danger = false,
  loading = false,
  onConfirm,
  onClose,
}: ConfirmDialogProps) {
  return (
    <Modal opened={opened} onClose={onClose} title={title} centered>
      <Stack>
        <Text>{message}</Text>
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose} disabled={loading}>
            Cancelar
          </Button>
          <Button {...(danger ? { color: 'red' } : {})} onClick={onConfirm} loading={loading}>
            {confirmLabel}
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
}

interface ReasonDialogProps {
  opened: boolean;
  title: string;
  description?: string;
  submitLabel: string;
  loading?: boolean;
  error?: string | null;
  /** Optional warning shown above the form (for example the identity check the board must do). */
  warning?: string;
  /** When set, the user must type this text (an account's user name) before the button is enabled; it is passed to `onSubmit`. */
  confirmText?: string;
  danger?: boolean;
  onSubmit: (reason: string, typed: string) => void;
  onClose: () => void;
}

/** Asks for the reason (3-200 characters) that is stored in the sensitive-access log / audit trail. */
export function ReasonDialog({
  opened,
  title,
  description,
  submitLabel,
  loading = false,
  error = null,
  warning,
  confirmText,
  danger = false,
  onSubmit,
  onClose,
}: ReasonDialogProps) {
  const {
    register,
    handleSubmit,
    reset,
    formState: { errors },
  } = useForm<ReasonForm>({ resolver: zodResolver(reasonFormSchema), defaultValues: { reason: '' } });

  const [typed, setTyped] = useState('');
  const confirmed = confirmText === undefined || usernameMatches(typed, confirmText);

  const close = () => {
    reset();
    setTyped('');
    onClose();
  };

  return (
    <Modal opened={opened} onClose={close} title={title} centered>
      <form onSubmit={handleSubmit((values) => onSubmit(values.reason, typed.trim()))} noValidate>
        <Stack>
          {warning ? <Alert color="orange">{warning}</Alert> : null}
          {description ? <Text size="sm">{description}</Text> : null}
          {confirmText !== undefined ? (
            <TextInput
              label={`Escribe el usuario «${confirmText}» para confirmar`}
              value={typed}
              onChange={(e) => setTyped(e.currentTarget.value)}
              autoComplete="off"
            />
          ) : null}
          <Textarea
            label="Motivo"
            description="Queda registrado. Entre 3 y 200 caracteres."
            autosize
            minRows={2}
            data-autofocus
            error={errors.reason?.message ?? error}
            {...register('reason')}
          />
          <Group justify="flex-end">
            <Button variant="default" onClick={close} disabled={loading}>
              Cancelar
            </Button>
            <Button type="submit" loading={loading} disabled={!confirmed} {...(danger ? { color: 'red' } : {})}>
              {submitLabel}
            </Button>
          </Group>
        </Stack>
      </form>
    </Modal>
  );
}
