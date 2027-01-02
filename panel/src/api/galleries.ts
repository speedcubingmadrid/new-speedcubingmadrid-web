// Galleries (phase 3): content editors and the board. Photos come from Drive every night; the panel publishes, hides,
// orders and picks the cover.
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { http } from "./client";
import type { components } from "./schema.gen";

export type GalleriesView = components["schemas"]["GalleriesView"];
export type GalleryListItem = components["schemas"]["GalleryListItem"];
export type GalleryDetail = components["schemas"]["GalleryDetail"];
export type AdminPhotoItem = components["schemas"]["AdminPhotoItem"];
export type DriveFolderItem = components["schemas"]["DriveFolderItem"];
export type CreateGalleryBody = components["schemas"]["CreateGalleryBody"];
export type UpdateGalleryBody = components["schemas"]["UpdateGalleryBody"];

const base = "/api/admin/galleries";

/** URL of a photo for the panel (hidden ones too); `v` changes when the file in Drive does. */
export const adminPhotoUrl = (galleryId: string, photo: AdminPhotoItem, size: "s" | "l") =>
  `${base}/${galleryId}/photos/${photo.id}/${size}?v=${encodeURIComponent(photo.version)}`;

export function useGalleries() {
  return useQuery({ queryKey: ["galleries"], queryFn: () => http.get<GalleriesView>(base), staleTime: 0 });
}

export function useGallery(id: string) {
  return useQuery({ queryKey: ["galleries", id], queryFn: () => http.get<GalleryDetail>(`${base}/${id}`), staleTime: 0 });
}

export function useDriveFolders(enabled: boolean) {
  return useQuery({
    queryKey: ["galleries", "folders"],
    queryFn: () => http.get<DriveFolderItem[]>(`${base}/folders`),
    enabled,
    staleTime: 0,
  });
}

function useGalleryMutation<TVars, TResult = void>(request: (vars: TVars) => Promise<TResult>) {
  const qc = useQueryClient();
  return useMutation({
    mutationFn: request,
    onSuccess: async () => {
      await qc.invalidateQueries({ queryKey: ["galleries"] });
    },
  });
}

export const useCreateGallery = () =>
  useGalleryMutation((body: CreateGalleryBody) => http.post<{ id: string; slug: string }>(base, body));
export const useUpdateGallery = (id: string) => useGalleryMutation((body: UpdateGalleryBody) => http.put(`${base}/${id}`, body));
export const useDeleteGallery = (id: string) => useGalleryMutation(() => http.delete(`${base}/${id}`));
export const useSetCover = (id: string) => useGalleryMutation((photoId: string | null) => http.put(`${base}/${id}/cover`, { photoId }));
export const useReorderPhotos = (id: string) => useGalleryMutation((photoIds: string[]) => http.put(`${base}/${id}/order`, { photoIds }));
export const useSetPhotoHidden = (id: string) =>
  useGalleryMutation((vars: { photoId: string; hidden: boolean }) => http.put(`${base}/${id}/photos/${vars.photoId}`, { hidden: vars.hidden }));
