# Invitaciones de amigos

Un local puede tener un único ticket **activo** con categoría `InvitacionClienteNuevo`. Se configura desde Tickets, tanto en administración como en el panel del propietario. Crear o activar esta categoría selecciona automáticamente la plantilla y habilita el programa; desactivarla, cambiar su categoría o eliminarla retira la oferta. La disponibilidad efectiva depende de la plantilla activa/publicada y sus fechas, sin exigir activar otra opción del local.

## Flujo

1. Un usuario de la audiencia activa del local ve «Recomienda este local a tus amigos» en `/negocio/:slug`, bajo sus puntos. Se muestran beneficio, descripción y condiciones.
2. Introduce el email del amigo. La API valida pertenencia, cuenta activa/registro completo, correo, autoinvitación, historial del destinatario y límites. La invitación y una copia reservada del ticket se guardan juntas.
3. Dynamic envía un email con nombre del invitador, local, beneficio, condiciones, caducidad y acceso a `/portal/tickets`. No se genera un enlace de difusión ni se concede la recompensa al invitador en este momento.
4. El amigo entra o se registra con ese correo. Al consultar sus locales o tickets, el portal asigna las invitaciones pendientes a su cuenta activa con registro completo y correo confirmado. El ticket conserva la caducidad fijada en el envío. La incorporación a la audiencia no concede consentimiento promocional ni entrega otro bono de bienvenida.
5. El personal del local valida el QR o código del ticket mediante el flujo habitual, incluyendo gasto mínimo y horarios. Solo después de un canje válido se crea el ticket del invitador, en la misma transacción que el canje y su registro de uso.
6. El invitador recibe el evento habitual `ticket_received` con origen `referral`; puede ver su regalo en Mis tickets. Recibe las mismas condiciones y beneficio que el amigo, con un código diferente y validez desde ese primer canje: los días configurados, o 30 días cuando la plantilla no define días desde la asignación.

Se permite una invitación por correo y local, independientemente de quién invita o de cambios posteriores de plantilla. No se permite invitar a alguien con audiencia/historial de tickets, puntos, bienvenida o vinculación al mismo local, aunque haya abandonado su audiencia. Se permiten 10 invitaciones por usuario y local en 24 horas. No se ha añadido equivalencia entre alias de email.

Los tickets con varios usos producen una sola recompensa por invitación, al primer canje correcto. Canjear el premio del invitador no genera otra recompensa. Se ha retirado la entrega anterior del premio de referido por regalar puntos.

## API y persistencia

- `GET /api/users/me/businesses/{negocioId}/referrals`: requiere autenticación y pertenencia activa; devuelve `{ ticket }`, con `null` si no hay oferta disponible.
- `POST /api/users/me/businesses/{negocioId}/referrals`: cuerpo `{ "email": "amigo@ejemplo.com" }`; devuelve identificador de invitación y mensaje de confirmación de cola. Devuelve 400 por datos inválidos, 403 por falta de pertenencia y 409 por duplicados, límite o falta de oferta.
- `fidelity_referral_invitations`: reserva, destinatario, ticket del amigo, premio del invitador, fechas y estado de envío. Índices únicos por local/correo y por ticket asociado.
- `fidelity_tickets.ActiveReferralBusinessId`: columna calculada con índice único para impedir dos plantillas activas de invitación en un local, incluso con peticiones simultáneas.
- Migración `20261107091328_AddFriendInvitations`: añade la tabla y el índice; si hay plantillas antiguas activas duplicadas, mantiene activa la de menor Id y desactiva las demás. Conserva las plantillas y los tickets ya asignados. Revisar esta selección al desplegar si existen duplicados históricos.

El canje bloquea la fila del ticket en MariaDB (`FOR UPDATE`) y confirma conjuntamente uso y premio. La reserva de invitaciones se serializa por plantilla; el índice único protege también la carrera entre distintas plantillas. Los contextos Fidelity y Negocios conservan sus transacciones independientes; la audiencia del destinatario se repara de forma repetible al consultar el portal.

## Correo y operación

`ReferralEmailWorker` procesa un correo cada 10 segundos. Usa `Notify:Smtp` y `FidelityQr:PublicBaseUrl`; SMTP deshabilitado mantiene las invitaciones pendientes. Ante fallos SMTP se guardan hasta ocho intentos con espera exponencial. Varios procesos usan `FOR UPDATE SKIP LOCKED`. El email se envía después de persistir la reserva y no se envían regalos caducados. Como en cualquier entrega SMTP sin idempotencia del proveedor, una caída después de enviar y antes de confirmar puede repetir el correo, pero no el ticket ni la recompensa.

Consulta de diagnóstico (no incluye datos de acceso):

```sql
SELECT Id, NegocioId, EmailAttempts, CreatedAtUtc, EmailSentAtUtc,
       NextEmailAttemptAtUtc, ClaimedAtUtc, RewardedAtUtc
FROM fidelity_referral_invitations
ORDER BY CreatedAtUtc DESC;
```

Las pruebas `ReferralTests` cubren el flujo con los servicios reales sobre EF InMemory, incluyendo canje y recompensa, condiciones rechazadas, copia del beneficio, identidad por correo confirmado, duplicados, clientes existentes, límites, configuración y reintentos. Las pruebas de interfaz cubren envío, ausencia de oferta y errores.

`MariaDbSerializesDuplicateInvitesClaimsAndRedemptions` usa un servidor MariaDB indicado por `DYNAMIC_REFERRAL_TEST_CONNECTION`; crea y elimina sus propias bases `dynamic_referral_it_*`. Comprueba ocho envíos simultáneos, cuatro reclamaciones simultáneas, ocho canjes simultáneos, tres trabajadores de correo simultáneos y la restricción de plantilla única. Sin esa variable, esta prueba se omite. `Integration/friend_invitation_migration.py` valida el SQL generado de la migración con datos históricos sintéticos en otra base aislada.

Validación local del 07/11/2026: compilación API/web/móvil, comprobación TypeScript web, 79 pruebas de Fidelity (incluyendo concurrencia real con MariaDB 11.4.5), 61 pruebas de Users, ocho pruebas de interfaz relacionadas y migración sobre datos históricos sintéticos correctas. ESLint de los nuevos archivos frontend también pasa. La comprobación TypeScript móvil encuentra incompatibilidades entre los tipos `csstype` de las dos instalaciones de dependencias y globales de pruebas en archivos compartidos; la compilación Vite móvil sí pasa. Se usa un remitente simulado en todas las pruebas de correo. Durante estas pruebas locales no se enviaron correos reales ni se aplicaron migraciones a bases existentes.

## Despliegue del 07/11/2026

Publicación `20261107T100251Z-6da87260` activada en producción con API, proxy y web. Se aplicó `20261107091328_AddFriendInvitations` a `dynamic_test`; los otros cuatro contextos no tenían migraciones pendientes. Se verificaron la tabla de invitaciones y el índice único, ambos servicios activos, web y `/portal/tickets` con HTTP 200 y rutas autenticadas con HTTP 401 sin sesión. El JavaScript público coincide por SHA-256 con la compilación local y contiene la interfaz de invitación. No hubo errores recientes en el registro de la API tras el arranque.

Antes de migrar se guardó `/home/dynamic/backups/dynamic-before-referrals-20261107T100226Z.sql.gz`. Los respaldos anteriores de API y proxy se comprimieron en `/home/dynamic/backups/previous-release-20261107T100226Z.tar.gz`, verificando su contenido antes de retirar las carpetas duplicadas. El despliegue conserva los respaldos de archivos con sufijo `.20261107T100251Z-6da87260.backup` en las rutas habituales. Esos respaldos de archivos no revierten la migración de datos.

La configuración protegida tiene SMTP habilitado y `FidelityQr:PublicBaseUrl=https://appdynamic.es`. No se enviaron invitaciones reales ni se hicieron canjes de clientes para validar el despliegue. No había plantillas activas de invitación ni duplicados; cada local debe crear y publicar su ticket para mostrar la opción. Tras el despliegue quedan aproximadamente 253 MiB libres en el servidor; conviene ampliar o liberar almacenamiento.
