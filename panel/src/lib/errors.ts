// Maps API errors to Spanish messages for the panel.
import { ApiRequestError } from "../api/http";

const BY_CODE: Record<string, string> = {
  concurrency_conflict:
    "Otra persona ha modificado este registro. Recarga la ficha e inténtalo de nuevo.",
  cannot_remove_own_board_role:
    "No puedes quitarte a ti mismo el rol de Junta directiva.",
  already_member: "Esta persona ya es socia en la fecha indicada.",
  not_found: "No se ha encontrado el registro.",
  confirmation_mismatch: "El usuario escrito no coincide con el de la cuenta.",
  two_factor_not_enabled:
    "Esta cuenta no tiene la verificación en dos pasos activada.",
  not_locked: "La cuenta no está bloqueada.",
  cannot_reset_self:
    "No puedes desactivar tu propia verificación en dos pasos desde el panel.",
  reason_required: "Indica el motivo (entre 3 y 200 caracteres).",
  membership_active:
    "La persona sigue siendo socia o tiene una suscripción activa: da de baja la cuota antes de borrar la cuenta.",
  cannot_erase_self: "No puedes borrar tu propia cuenta desde el panel.",
  reauth_required:
    "Hace falta confirmar tu identidad para hacer esto. Inténtalo de nuevo y pulsa Continuar.",
  csrf_invalid: "La sesión de seguridad ha caducado. Recarga la página.",
  file_too_large: "El archivo supera el máximo de 20 MB.",
  file_type_not_allowed:
    "Solo se admiten PDF, Word, Excel, OpenDocument, PNG y JPG.",
  file_required: "Elige un archivo.",
  title_invalid: "El título debe tener entre 3 y 150 caracteres.",
  category_invalid: "Elige una categoría válida.",
  date_invalid: "La fecha no es válida.",
  date_not_in_year: "La fecha tiene que ser del año de la carpeta de Drive.",
  competition_not_found: "La WCA no tiene ninguna competición con ese identificador.",
  wca_id_not_linked: "Ninguna cuenta tiene vinculado ese WCA ID.",
  season_not_found: "No existe esa temporada.",
  competition_not_in_season: "La competición no está en la temporada.",
  participant_not_found: "Esa persona no participa en la temporada.",
  nif_required:
    "La persona es mayor de edad y no tiene NIF: debe añadirlo en «Mi cuenta» antes del alta.",
};

export function errorMessage(error: unknown): string {
  if (error instanceof ApiRequestError) {
    if (error.code && BY_CODE[error.code]) return BY_CODE[error.code] as string;
    switch (error.status) {
      case 0:
        return "No se ha podido conectar con el servidor.";
      case 401:
        return "Tu sesión ha caducado. Vuelve a entrar.";
      case 403:
        return "No tienes permiso para hacer esto.";
      case 404:
        return "No se ha encontrado el registro.";
      case 409:
        return error.message !== `HTTP 409`
          ? error.message
          : "La operación entra en conflicto con el estado actual.";
      case 400:
      case 422:
        return error.message !== `HTTP ${error.status}`
          ? error.message
          : "Los datos enviados no son válidos.";
      default:
        return "Ha ocurrido un error inesperado. Inténtalo de nuevo.";
    }
  }
  return "Ha ocurrido un error inesperado. Inténtalo de nuevo.";
}
