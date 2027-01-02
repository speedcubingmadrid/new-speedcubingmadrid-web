import { useState } from "react";
import { Link, useNavigate } from "react-router";
import { Alert, Anchor, Badge, Button, Card, Group, Modal, Select, Stack, Table, Text, TextInput, Textarea, Title } from "@mantine/core";
import { notifications } from "@mantine/notifications";
import { useCreateGallery, useDriveFolders, useGalleries } from "../../api/galleries";
import { ErrorNotice, Loading } from "../../components/common";
import { errorMessage } from "../../lib/errors";
import { formatDate, formatDateTime } from "../../lib/format";
import { photosText } from "../../lib/galleries";

/** Galleries (phase 3, D-092): each one reads a folder "Galerías/<year>/<gallery>" in Drive every night (and its photographer subfolders); members see it once published. */
export function GalleriesPage() {
  const list = useGalleries();
  const [creating, setCreating] = useState(false);
  if (list.isPending) return <Loading />;
  if (list.isError) return <ErrorNotice error={list.error} onRetry={() => void list.refetch()} />;
  const { driveConfigured, items } = list.data;
  return (
    <Stack>
      <Group justify="space-between">
        <Title order={2}>Galerías</Title>
        <Button disabled={!driveConfigured} onClick={() => setCreating(true)}>
          Nueva galería
        </Button>
      </Group>
      <Text size="sm" c="dimmed">
        Las fotos se suben a una carpeta dentro de «Galerías» en la unidad compartida de Drive. Cada noche, a las 3:00, la web
        recoge las nuevas (optimizadas y sin datos de ubicación) y quita las que se hayan borrado en Drive. Las galerías son
        solo para socios y no se ven hasta que se publican: antes, oculta las fotos de quien no haya dado su consentimiento.
      </Text>
      {!driveConfigured ? (
        <Alert color="yellow" role="status">
          Falta configurar en el servidor la carpeta «Galerías» de Drive. Hasta entonces no se pueden crear galerías.
        </Alert>
      ) : null}
      <Card withBorder>
        {items.length === 0 ? (
          <Text>Todavía no hay galerías.</Text>
        ) : (
          <Table.ScrollContainer minWidth={720}>
            <Table data-testid="galleries">
              <Table.Thead>
                <Table.Tr>
                  <Table.Th>Fecha</Table.Th>
                  <Table.Th>Galería</Table.Th>
                  <Table.Th>Fotos</Table.Th>
                  <Table.Th>Estado</Table.Th>
                  <Table.Th>Última lectura de Drive</Table.Th>
                </Table.Tr>
              </Table.Thead>
              <Table.Tbody>
                {items.map((g) => (
                  <Table.Tr key={g.id}>
                    <Table.Td>{formatDate(g.date)}</Table.Td>
                    <Table.Td>
                      <Anchor component={Link} to={`/galerias/${g.id}`}>
                        {g.title}
                      </Anchor>
                    </Table.Td>
                    <Table.Td>{photosText(g.photos, g.hiddenPhotos)}</Table.Td>
                    <Table.Td>
                      {g.published ? <Badge color="green">Publicada</Badge> : <Badge color="gray">Sin publicar</Badge>}
                      {g.lastSyncError ? (
                        <Badge color="orange" ml="xs">
                          Revisar
                        </Badge>
                      ) : null}
                    </Table.Td>
                    <Table.Td>{g.lastSyncedAt ? formatDateTime(g.lastSyncedAt) : "Esta noche"}</Table.Td>
                  </Table.Tr>
                ))}
              </Table.Tbody>
            </Table>
          </Table.ScrollContainer>
        )}
      </Card>
      {creating ? <CreateGalleryModal onClose={() => setCreating(false)} /> : null}
    </Stack>
  );
}

function CreateGalleryModal({ onClose }: { onClose: () => void }) {
  const folders = useDriveFolders(true);
  const create = useCreateGallery();
  const navigate = useNavigate();
  const [title, setTitle] = useState("");
  const [date, setDate] = useState("");
  const [description, setDescription] = useState("");
  const [folder, setFolder] = useState<string | null>(null);
  const year = folders.data?.find((f) => f.id === folder)?.year;
  const submit = () =>
    create.mutate(
      { title, date: date || null, description: description || null, driveFolderId: folder },
      {
        onSuccess: (created) => {
          notifications.show({ message: "Galería creada. Las fotos aparecerán después de la lectura de esta noche." });
          void navigate(`/galerias/${created.id}`);
        },
        onError: (error) => notifications.show({ color: "red", message: errorMessage(error) }),
      },
    );
  return (
    <Modal opened onClose={onClose} title="Nueva galería" centered>
      <Stack>
        {folders.isError ? <ErrorNotice error={folders.error} onRetry={() => void folders.refetch()} /> : null}
        <Select
          label="Carpeta de Drive"
          description="Una carpeta «Galerías/año/galería» de Drive que no sea ya de otra galería. Dentro, las fotos sueltas o una subcarpeta por fotógrafo."
          placeholder={folders.isPending ? "Cargando…" : "Elige una carpeta"}
          data={(folders.data ?? []).map((f) => ({ value: f.id, label: `${f.year} / ${f.name}` }))}
          value={folder}
          onChange={(value) => {
            setFolder(value);
            const picked = folders.data?.find((f) => f.id === value);
            if (picked && title === "") setTitle(picked.name);
            if (picked && !date.startsWith(`${picked.year}-`)) setDate("");
          }}
          nothingFoundMessage="No hay carpetas libres"
          searchable
          required
        />
        <TextInput label="Título" value={title} onChange={(e) => setTitle(e.currentTarget.value)} maxLength={150} required />
        <TextInput
          label="Fecha"
          description={year ? `Del año de la carpeta (${year}).` : undefined}
          type="date"
          value={date}
          min={year ? `${year}-01-01` : undefined}
          max={year ? `${year}-12-31` : undefined}
          onChange={(e) => setDate(e.currentTarget.value)}
          required
        />
        <Textarea label="Descripción (opcional)" value={description} onChange={(e) => setDescription(e.currentTarget.value)} maxLength={2000} autosize minRows={2} />
        <Group justify="flex-end">
          <Button variant="default" onClick={onClose}>
            Cancelar
          </Button>
          <Button loading={create.isPending} disabled={!folder || !date || title.trim().length < 3} onClick={submit}>
            Crear
          </Button>
        </Group>
      </Stack>
    </Modal>
  );
}
