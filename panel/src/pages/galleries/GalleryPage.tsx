import { useState } from "react";
import { Link, useNavigate, useParams } from "react-router";
import {
  ActionIcon,
  Alert,
  Anchor,
  Badge,
  Button,
  Card,
  Group,
  Image,
  SimpleGrid,
  Stack,
  Switch,
  Text,
  TextInput,
  Textarea,
  Title,
  Tooltip,
} from "@mantine/core";
import { notifications } from "@mantine/notifications";
import {
  adminPhotoUrl,
  useDeleteGallery,
  useGallery,
  useReorderPhotos,
  useSetCover,
  useSetPhotoHidden,
  useUpdateGallery,
  type GalleryDetail,
} from "../../api/galleries";
import { ErrorNotice, Loading } from "../../components/common";
import { ConfirmDialog } from "../../components/dialogs";
import { errorMessage } from "../../lib/errors";
import { formatDateTime } from "../../lib/format";
import { moved, photosText } from "../../lib/galleries";

const fail = (error: unknown) => notifications.show({ color: "red", message: errorMessage(error) });

/** One gallery: its data and publication, and its photos (cover, order, hide). */
export function GalleryPage() {
  const { id = "" } = useParams();
  const gallery = useGallery(id);
  if (gallery.isPending) return <Loading />;
  if (gallery.isError) return <ErrorNotice error={gallery.error} onRetry={() => void gallery.refetch()} />;
  return <GalleryView key={gallery.data.id} gallery={gallery.data} />;
}

function GalleryView({ gallery }: { gallery: GalleryDetail }) {
  const navigate = useNavigate();
  const update = useUpdateGallery(gallery.id);
  const remove = useDeleteGallery(gallery.id);
  const cover = useSetCover(gallery.id);
  const reorder = useReorderPhotos(gallery.id);
  const hide = useSetPhotoHidden(gallery.id);
  const [title, setTitle] = useState(gallery.title);
  const [date, setDate] = useState(gallery.date);
  const [description, setDescription] = useState(gallery.description ?? "");
  const [confirmDelete, setConfirmDelete] = useState(false);
  const busy = cover.isPending || reorder.isPending || hide.isPending;
  const ids = gallery.photos.map((p) => p.id);
  const hidden = gallery.photos.filter((p) => p.hidden).length;

  const save = (published: boolean) =>
    update.mutate(
      { title, date, description: description || null, published },
      {
        onSuccess: () =>
          notifications.show({
            message: published !== gallery.published ? (published ? "Galería publicada." : "Galería retirada.") : "Cambios guardados.",
          }),
        onError: fail,
      },
    );

  return (
    <Stack>
      <Anchor component={Link} to="/galerias" size="sm">
        ← Galerías
      </Anchor>
      <Group justify="space-between">
        <Title order={2}>{gallery.title}</Title>
        {gallery.published ? <Badge color="green">Publicada</Badge> : <Badge color="gray">Sin publicar</Badge>}
      </Group>

      <Card withBorder>
        <Stack>
          <TextInput label="Título" value={title} onChange={(e) => setTitle(e.currentTarget.value)} maxLength={150} />
          <TextInput
            label="Fecha"
            description={`Del año de la carpeta (${gallery.year}).`}
            type="date"
            value={date}
            min={`${gallery.year}-01-01`}
            max={`${gallery.year}-12-31`}
            onChange={(e) => setDate(e.currentTarget.value)}
          />
          <Textarea label="Descripción" value={description} onChange={(e) => setDescription(e.currentTarget.value)} maxLength={2000} autosize minRows={2} />
          <Text size="sm">
            Carpeta de Drive: <strong>{gallery.driveFolderName ?? "no encontrada"}</strong> · {photosText(gallery.photos.length, hidden)} ·
            Última lectura: {gallery.lastSyncedAt ? formatDateTime(gallery.lastSyncedAt) : "esta noche"}
          </Text>
          {gallery.lastSyncError ? (
            <Alert color="orange" role="status">
              {gallery.lastSyncError}
            </Alert>
          ) : null}
          <Group justify="space-between">
            <Switch
              label="Publicada (la ven los socios)"
              checked={gallery.published}
              disabled={update.isPending}
              onChange={(e) => save(e.currentTarget.checked)}
            />
            <Group>
              <Button variant="default" color="red" onClick={() => setConfirmDelete(true)}>
                Borrar galería
              </Button>
              <Button loading={update.isPending} onClick={() => save(gallery.published)}>
                Guardar
              </Button>
            </Group>
          </Group>
        </Stack>
      </Card>

      <Title order={3} size="h4">
        Fotos
      </Title>
      {gallery.photos.length === 0 ? (
        <Text>Todavía no hay fotos. Súbelas a la carpeta de Drive: aparecerán aquí después de la lectura de esta noche.</Text>
      ) : (
        <SimpleGrid cols={{ base: 2, sm: 3, md: 4 }} data-testid="gallery-photos">
          {gallery.photos.map((photo, index) => (
            <Card key={photo.id} withBorder padding="xs" opacity={photo.hidden ? 0.5 : 1}>
              <Card.Section>
                <Image src={adminPhotoUrl(gallery.id, photo, "s")} alt={photo.fileName} h={140} fit="cover" loading="lazy" />
              </Card.Section>
              <Text size="xs" mt="xs" truncate title={photo.fileName}>
                {photo.fileName}
              </Text>
              {photo.photographer ? (
                <Text size="xs" c="dimmed" truncate title={photo.photographer}>
                  Fotógrafo: {photo.photographer}
                </Text>
              ) : null}
              <Group gap={4} mt={4}>
                {gallery.coverPhotoId === photo.id ? <Badge size="xs">Portada</Badge> : null}
                {photo.hidden ? (
                  <Badge size="xs" color="gray">
                    Oculta
                  </Badge>
                ) : null}
              </Group>
              <Group gap={4} mt="xs" wrap="nowrap">
                <Tooltip label="Mover antes">
                  <ActionIcon
                    variant="default"
                    aria-label={`Mover ${photo.fileName} antes`}
                    disabled={busy || index === 0}
                    onClick={() => reorder.mutate(moved(ids, index, -1), { onError: fail })}
                  >
                    ←
                  </ActionIcon>
                </Tooltip>
                <Tooltip label="Mover después">
                  <ActionIcon
                    variant="default"
                    aria-label={`Mover ${photo.fileName} después`}
                    disabled={busy || index === ids.length - 1}
                    onClick={() => reorder.mutate(moved(ids, index, 1), { onError: fail })}
                  >
                    →
                  </ActionIcon>
                </Tooltip>
                <Button
                  size="compact-xs"
                  variant="subtle"
                  disabled={busy}
                  onClick={() => hide.mutate({ photoId: photo.id, hidden: !photo.hidden }, { onError: fail })}
                >
                  {photo.hidden ? "Mostrar" : "Ocultar"}
                </Button>
                {!photo.hidden && gallery.coverPhotoId !== photo.id ? (
                  <Button size="compact-xs" variant="subtle" disabled={busy} onClick={() => cover.mutate(photo.id, { onError: fail })}>
                    Portada
                  </Button>
                ) : null}
              </Group>
            </Card>
          ))}
        </SimpleGrid>
      )}

      <ConfirmDialog
        opened={confirmDelete}
        title="Borrar galería"
        message="Se borra la galería de la web. Las fotos siguen en la carpeta de Drive."
        confirmLabel="Borrar"
        danger
        loading={remove.isPending}
        onConfirm={() =>
          remove.mutate(undefined, {
            onSuccess: () => {
              notifications.show({ message: "Galería borrada." });
              void navigate("/galerias");
            },
            onError: fail,
          })
        }
        onClose={() => setConfirmDelete(false)}
      />
    </Stack>
  );
}
