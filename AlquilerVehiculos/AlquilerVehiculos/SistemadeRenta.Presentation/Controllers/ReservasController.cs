using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Authorization;
using Microsoft.EntityFrameworkCore;
using SistemadeRenta.Domain.Entities;
using SistemadeRenta.Persistence.Context;
using SistemadeRenta.Presentation.Models;
using System.Security.Claims;

namespace SistemadeRenta.Presentation.Controllers
{
    public class ReservasController : Controller
    {
        private readonly SistemadeRentaContext _context;

        public ReservasController(SistemadeRentaContext context)
        {
            _context = context;
        }

        // Catalogo publico

        public async Task<IActionResult> Index()
        {
            var vehiculos = await _context.Vehiculos
                .AsNoTracking()
                .Where(v => v.Estado == "Disponible")
                .ToListAsync();

            var ids = vehiculos.Select(v => v.IdVehiculo).ToList();

            var imagenes = await _context.VehiculoImagenes
                .AsNoTracking()
                .Where(i => ids.Contains(i.IdVehiculo))
                .OrderBy(i => i.Orden)
                .ToListAsync();

            var model = vehiculos.Select(v =>
                new VehiculoConFotosViewModel
                {
                    Vehiculo = v,
                    Fotos = imagenes
                        .Where(i => i.IdVehiculo == v.IdVehiculo)
                        .Select(i => i.ImagenUrl)
                        .ToList()
                }).ToList();

            return View(model);
        }

        //Detalles del Vehiculo

        public async Task<IActionResult> Detalles(int id)
        {
            var vehiculo = await _context.Vehiculos
                .AsNoTracking()
                .FirstOrDefaultAsync(v => v.IdVehiculo == id);

            if (vehiculo == null)
                return NotFound();

            var fotos = await _context.VehiculoImagenes
                .AsNoTracking()
                .Where(i => i.IdVehiculo == id)
                .OrderBy(i => i.Orden)
                .Select(i => i.ImagenUrl)
                .ToListAsync();

            var model = new VehiculoConFotosViewModel
            {
                Vehiculo = vehiculo,
                Fotos = fotos
            };

            return View(model);
        }

        //Formulario de Reserva

        [HttpGet]
        [Authorize(Roles = "Cliente,Usuario")]
        public async Task<IActionResult> Crear(int id)

        {
            var vehiculo = await _context.Vehiculos
                .AsNoTracking()
                .FirstOrDefaultAsync(v => v.IdVehiculo == id);

            if (vehiculo == null)
                return NotFound();

            if (vehiculo.Estado != "Disponible")
                return RedirectToAction(nameof(Index));

            var model = new CrearReservaViewModel
            {
                IdVehiculo = vehiculo.IdVehiculo,
                NombreVehiculo = vehiculo.Marca + " " + vehiculo.Modelo,
                PrecioPorDia = vehiculo.PrecioPorDia,
                FechaInicio = DateTime.Now.AddDays(1),
                FechaFin = DateTime.Now.AddDays(2)
            };

            return View(model);
        }

        // Guardar solicitud

        [HttpPost]
        [Authorize(Roles = "Cliente,Usuario")]
        [ValidateAntiForgeryToken]
   
        public async Task<IActionResult> Crear(CrearReservaViewModel model)

        {
            if (!int.TryParse(
                 User.FindFirstValue(ClaimTypes.NameIdentifier),
                 out var idUsuario))
            {
                return Challenge();
            }
            var vehiculo = await _context.Vehiculos
                .FirstOrDefaultAsync(v => v.IdVehiculo == model.IdVehiculo);

            if (vehiculo == null)
                return NotFound();

            model.NombreVehiculo = vehiculo.Marca + " " + vehiculo.Modelo;
            model.PrecioPorDia = vehiculo.PrecioPorDia;

            if (vehiculo.Estado != "Disponible")
            {
                ModelState.AddModelError("", "Este vehículo no está disponible.");
            }

            if (model.FechaInicio <= DateTime.Now)
            {
                ModelState.AddModelError(
                    nameof(model.FechaInicio),
                    "La fecha de recogida debe ser futura.");
            }

            if (model.FechaFin <= model.FechaInicio)
            {
                ModelState.AddModelError(
                    nameof(model.FechaFin),
                    "La devolución debe ser posterior a la recogida.");
            }

            if (!ModelState.IsValid)
                return View(model);

            // Comprobar reservas aprobadas
            // Comprobar reservas aprobadas
            bool conflicto = await ExisteConflictoAsync(
                 model.IdVehiculo,
                 model.FechaInicio,
                 model.FechaFin);

            if (conflicto)
            {
                ModelState.AddModelError("",
                    "El vehículo no está disponible en esas fechas.");

                return View(model);
            }

            // Calcular costo
            decimal horas = (decimal)(
                model.FechaFin - model.FechaInicio).TotalHours;

            int dias = (int)Math.Ceiling(horas / 24);

            decimal costo = dias * vehiculo.PrecioPorDia;


            // Buscamos el perfil asociado a la cuenta autenticada.
            var cliente = await _context.Clientes
                .FirstOrDefaultAsync(c => c.IdUsuario == idUsuario);

            var documento = model.DocumentoIdentidad.Trim();

            if (cliente != null &&
                cliente.DocumentoIdentidad != documento)
            {
                ModelState.AddModelError(
                    nameof(model.DocumentoIdentidad),
                    "El documento no coincide con el registrado en tu cuenta. "
                    + "Contacta al personal si necesitas corregirlo.");

                return View(model);
            }

            if (cliente == null)
            {
                var documentoRegistrado = await _context.Clientes
                    .AnyAsync(c => c.DocumentoIdentidad == documento);

                if (documentoRegistrado)
                {
                    ModelState.AddModelError(
                        nameof(model.DocumentoIdentidad),
                        "Este documento ya está registrado. "
                        + "Contacta al personal para verificar su vinculación "
                        + "con tu cuenta.");

                    return View(model);
                }

                cliente = new Cliente
                {
                    IdUsuario = idUsuario,
                    Nombre = model.Nombre.Trim(),
                    Apellido = model.Apellido.Trim(),
                    DocumentoIdentidad = documento,
                    EstadoVerificacion = "Pendiente"
                };

                _context.Clientes.Add(cliente);
            }
           

            // Generar código de seguimiento único
            string codigo;

            do
            {
                codigo = "RES-" +
                    Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();

            } while (await _context.Reservas.AnyAsync(
                r => r.CodigoSeguimiento == codigo));

            // Crear reserva
            var reserva = new Reserva
            {
                Cliente = cliente,
                IdVehiculo = vehiculo.IdVehiculo,
                FechaInicio = model.FechaInicio,
                FechaFin = model.FechaFin,
                CostoEstimado = costo,
                EstadoReserva = "Pendiente",
                CodigoSeguimiento = codigo
            };

            _context.Reservas.Add(reserva);

            await _context.SaveChangesAsync();

            // Enviar datos a la pantalla de confirmación
            TempData["CodigoSeguimiento"] = codigo;
            TempData["CostoReserva"] = costo.ToString("C");

            return RedirectToAction(nameof(Confirmacion));
        }

        // Confirmacion para el cliente

        [HttpGet]
        public IActionResult Confirmacion()
        {
            return View();
        }

        [HttpGet]
        [Authorize(Roles = "Cliente,Usuario")]
        public async Task<IActionResult> MisReservas()
        {
            if (!int.TryParse(
                User.FindFirstValue(ClaimTypes.NameIdentifier),
                out var idUsuario))
            {
                return Challenge();
            }

            var reservas = await _context.Reservas
                .AsNoTracking()
                .Include(r => r.Cliente)
                .Include(r => r.Vehiculo)
                .Where(r => r.Cliente.IdUsuario == idUsuario)
                .OrderByDescending(r => r.FechaInicio)
                .ToListAsync();

            var idsVehiculos = reservas
                .Select(r => r.IdVehiculo)
                .Distinct()
                .ToList();

            var fotos = await _context.VehiculoImagenes
                .AsNoTracking()
                .Where(f => idsVehiculos.Contains(f.IdVehiculo))
                .OrderBy(f => f.Orden)
                .ThenBy(f => f.IdVehiculoImagen)
                .Select(f => new
                {
                    f.IdVehiculo,
                    f.ImagenUrl
                })
                .ToListAsync();

            ViewData["FotosPrincipales"] = fotos
                .GroupBy(f => f.IdVehiculo)
                .ToDictionary(
                    grupo => grupo.Key,
                    grupo => grupo.First().ImagenUrl);

            return View(reservas);
        }

        // Panel de administrador

        [Authorize(Roles = "Administrador")]
        [HttpGet]
        public async Task<IActionResult> Solicitudes()
        {
            var solicitudes = await _context.Reservas
                .AsNoTracking()
                .Include(r => r.Cliente)
                .Include(r => r.Vehiculo)
                .Where(r => r.EstadoReserva == "Pendiente")
                .OrderByDescending(r => r.FechaInicio)
                .ToListAsync();

            return View(solicitudes);
        }

        // Aprovar Solicitud

        [Authorize(Roles = "Administrador")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Aprobar(int id)
        {
            var reserva = await _context.Reservas
                .FirstOrDefaultAsync(r => r.IdReserva == id);

            if (reserva == null)
                return NotFound();

            if (reserva.EstadoReserva != "Pendiente")
            {
                TempData["Mensaje"] =
                    "Esta solicitud ya fue procesada.";

                return RedirectToAction(nameof(Solicitudes));
            }

            bool conflicto = await ExisteConflictoAsync(
                 reserva.IdVehiculo,
                 reserva.FechaInicio,
                  reserva.FechaFin,
                 reserva.IdReserva);

            if (conflicto)
            {
                TempData["Mensaje"] =
                    "No se puede aprobar: las fechas coinciden con una reserva" + "o un alquiler, o no respetan las 24 horas de separación.";
                return RedirectToAction(nameof(Solicitudes));
            }

            reserva.EstadoReserva = "Aprobada";

            await _context.SaveChangesAsync();

            TempData["Mensaje"] =
                "La solicitud fue aprobada correctamente.";

            return RedirectToAction(nameof(Solicitudes));
        }

        // Rechazar Solicitud


        [Authorize(Roles = "Administrador")]
        [HttpPost]
        [ValidateAntiForgeryToken]
        public async Task<IActionResult> Rechazar(int id)
        {
            var reserva = await _context.Reservas
                .FirstOrDefaultAsync(r => r.IdReserva == id);

            if (reserva == null)
                return NotFound();

            if (reserva.EstadoReserva != "Pendiente")
            {
                TempData["Mensaje"] =
                    "Esta solicitud ya fue procesada.";

                return RedirectToAction(nameof(Solicitudes));
            }

            reserva.EstadoReserva = "Rechazada";

            await _context.SaveChangesAsync();

            TempData["Mensaje"] =
                "La solicitud fue rechazada correctamente.";

            return RedirectToAction(nameof(Solicitudes));
        }

        [HttpGet]
        [Authorize(Roles = "Cliente,Usuario")]
        public IActionResult Consultar()
        {
            return RedirectToAction(nameof(MisReservas));
        }

        [HttpPost]
        [Authorize(Roles = "Cliente,Usuario")]
        [ValidateAntiForgeryToken]
        public IActionResult Consultar(ConsultarReservaViewModel model)
        {
            return RedirectToAction(nameof(MisReservas));
        }

        private async Task<bool> ExisteConflictoAsync(
              int idVehiculo,
              DateTime fechaInicio,
              DateTime fechaFin,
              int? idReservaExcluir = null)
        {
            var finConMargen = fechaFin.AddHours(24);

            var conflictoReserva = await _context.Reservas
                .AnyAsync(r =>
                    r.IdVehiculo == idVehiculo &&
                    (!idReservaExcluir.HasValue ||
                     r.IdReserva != idReservaExcluir.Value) &&
                    (r.EstadoReserva == "Aprobada" ||
                     r.EstadoReserva == "Pagada") &&
                    fechaInicio < r.FechaFin.AddHours(24) &&
                    finConMargen > r.FechaInicio);

            if (conflictoReserva)
                return true;

            return await _context.AlquilerContratos
                .AnyAsync(c =>
                    c.IdVehiculo == idVehiculo &&
                    c.Estado == "Activo" &&
                    fechaInicio < c.FechaDevolucion.AddHours(24) &&
                    finConMargen > c.FechaSalida);
        }

    }
}
