# MVP review on staging (E1)

_Board walk-through of `https://new.speedcubingmadrid.org` before tagging the MVP (M6.7). Written in Spanish on purpose:
it is read and filled in by the board. Claude triages the notes at the end of this file and fixes the blocking ones._

---

## Guion para la junta

**Duración:** unos 60–90 minutos por persona. Se puede repartir: cada persona hace uno o dos bloques.

### Antes de empezar

- Es una web **de pruebas**: lo que hagáis no afecta a la web actual ni a socios reales, y los pagos son de mentira.
- **Correos:** staging solo envía correos a las direcciones de una lista permitida. Pasad a quien administra la web la
  dirección que vais a usar para registraros, o no os llegará ningún correo. Si usáis Hotmail/Outlook, mirad también en
  "Correo no deseado".
- **Tarjetas de prueba** (cualquier fecha futura, cualquier CVC, cualquier código postal):

  | Tarjeta | Qué pasa |
  | --- | --- |
  | `4242 4242 4242 4242` | Pago correcto |
  | `4000 0000 0000 0002` | Tarjeta rechazada |
  | `4000 0025 0000 3155` | Pide verificación 3D Secure (pulsad "Complete" o "Fail") |

- Probad **en el móvil y en el ordenador**. Si podéis, también en otro navegador.
- **No uséis datos reales de terceros.** Para menores, inventad los datos.
- Para cada cosa que veáis, apuntad: **dónde** (página o captura), **qué esperabais**, **qué pasó** y si **bloquea**
  (no se puede publicar así) o es **mejora**. Las notas van al final de este documento o en un mensaje, como os sea más
  cómodo.

### Bloque 1 — Web pública (sin entrar)

1. Portada: textos, imágenes, enlaces del menú y del pie. ¿Falta algo de la web actual que sí debería estar?
2. Menú: cada apartado y submenú. "Galería", "Liga" y "Donar" muestran a propósito un aviso de "no disponible todavía".
3. `/eventos`: las competiciones de Madrid que aparecen, ¿son las correctas?
4. `/blog`: listado, categorías y una entrada. (Las entradas son de ejemplo hasta que se migre el contenido.)
5. `/guia-padres`, `/speedcubing`, `/documentos`, `/socios` (lista pública de socios).
6. `/contacto`: enviad un mensaje. ¿Llega a la dirección de contacto de la asociación?
7. Textos legales del pie (aviso legal, privacidad, cookies, condiciones de la cuota). Son borradores pendientes de
   revisión por el asesor: comprobad sobre todo que los datos de la asociación son correctos.

### Bloque 2 — Cuenta de usuario

1. `/registro`: cread una cuenta. Probad una contraseña débil y un correo ya registrado.
2. Correo de confirmación: pulsad el enlace. En "Mi cuenta → Datos" probad también "Reenviar el correo de confirmación"
   con una cuenta sin confirmar.
3. "Mi cuenta → Cerrar sesión" y volver a entrar en `/acceder`. Equivocaos de contraseña 2–3 veces y ved el mensaje.
4. `/recuperar`: pedid cambiar la contraseña y usad el enlace del correo.
5. "Mi cuenta → Datos": cambiad nombre, correo (llega un correo para confirmarlo) y completad el perfil si lo pide.
6. "Mi cuenta → Acceso y seguridad": activad la verificación en dos pasos con una app (Google Authenticator, Authy…),
   guardad los códigos de recuperación, cerrad sesión y entrad con el código. Probad también entrar con un código de
   recuperación. Ved la lista de sesiones abiertas.
7. "Mis datos": descargad la copia de vuestros datos. (La petición de borrado la probamos en el bloque 5.)
8. Cuenta de un **menor**: registrad a alguien con fecha de nacimiento de menos de 18 años y comprobad que pide los datos
   del tutor.

### Bloque 3 — Hacerse socio y la cuota

1. Sin entrar, `/hazte-socio`: haced el asistente completo (cuenta, datos, consentimientos, resumen) y pagad con
   `4242…`. Debéis llegar a "Gracias" y recibir el correo de bienvenida.
2. "Mi cuenta → Socio": estado, fecha de renovación, recibo descargable.
3. Botón para gestionar la suscripción (portal de Stripe): cambiad la tarjeta y **cancelad** la renovación. La web debe
   mostrar "se cancela el …" y seguir siendo socio hasta esa fecha. Después **reactivad** desde el portal.
4. Con otra cuenta, pagad con la tarjeta rechazada `4000…0002` y luego con la de 3D Secure `4000…3155` (una vez "Fail",
   otra "Complete"). Los mensajes, ¿se entienden?
5. Siendo socio: el menú "Área socios" aparece; entrad en "Documentos de socios". Sin ser socio no debe verse.
6. `/socios`: ¿aparecéis en la lista pública según lo que marcasteis en los consentimientos?

### Bloque 4 — Panel de administración (solo junta)

Se entra con el **candado** de la esquina derecha del menú (si vuestra cuenta tiene el rol) o en `/admin/`, con
"Entrar con Google" y la cuenta `@speedcubingmadrid.org`.

1. Inicio: los números (socios activos, altas y bajas recientes, pagos pendientes, menores).
2. "Socios" y "Personas": búsqueda y filtros. Abrid la ficha de alguien que hayáis creado en el bloque 3.
3. En la ficha: "Ver" un dato sensible (pide motivo; puede pedir que confirméis la identidad con Google). Luego mirad la
   pestaña "Historial": vuestra consulta debe aparecer.
4. **Alta manual** (efectivo/transferencia/Bizum) a una persona que no sea socia; después **baja manual** (al final del
   periodo y inmediata). Probad "Reenviar correo de bienvenida".
5. "Socio desde" histórico: editadlo con un motivo.
6. "Exportar": sacad un Excel con algunos filtros y columnas. Abridlo y comprobad que es útil para la junta.
7. "Documentos de socios": subid un PDF, editad título/categoría y borradlo. Comprobad desde la web (bloque 3.5) que los
   socios lo ven.
8. "Seguridad de la cuenta" en una ficha de prueba: desbloquear, cerrar sesiones, restablecer la verificación en dos pasos.
9. "Roles en la web": dad y quitad un rol a una cuenta de prueba.
10. "Sistema": tareas programadas, última copia de seguridad y registro de auditoría.
11. Cerrad la sesión con "Salir".

### Bloque 5 — Privacidad y borrado

1. Desde la web, con una cuenta de prueba **que no sea socia**: "Mis datos → pedir borrado".
2. En el panel, "Privacidad": abrid la petición, leed el motivo y **borrad la cuenta** (escribiendo el usuario).
3. Comprobad que esa cuenta ya no puede entrar y que en "Personas" aparece anonimizada.
4. Desde la ficha de otra cuenta de prueba, "Borrar cuenta" directamente. Con un socio debe negarse hasta darlo de baja.

### Qué no hace falta revisar todavía

- Textos de ejemplo del blog, la guía de padres y la portada que aún no se han sustituido por los definitivos.
- Liga, galería, donaciones y vinculación con la WCA: son fases posteriores al MVP.
- La web actual en WordPress sigue funcionando; el cambio de dominio se hará al final.

---

## Notas

| # | Quién | Dónde | Qué pasó / qué esperabas | Bloquea / mejora | Estado |
| --- | --- | --- | --- | --- | --- |
| 1 |  |  |  |  |  |

Back to [functional docs](README.md).
