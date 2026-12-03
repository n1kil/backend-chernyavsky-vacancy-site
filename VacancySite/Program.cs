using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using System;
using System.Linq;
using VacancySite.Data;
using VacancySite.Models;
using Microsoft.EntityFrameworkCore;
using DotNetEnv;

namespace VacancySite
{
    public class Program
    {
        public static void Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            Env.Load();
            var connectionString = Environment.GetEnvironmentVariable("DATABASE_URL");

            if (string.IsNullOrEmpty(connectionString))
            {
                throw new Exception("DATABASE_URL не найден в .env");
            }

            builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

            var app = builder.Build();

            app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

            // GET /api/vacancies
            app.MapGet("/api/vacancies", async (AppDbContext db) =>
            {
                var vacancies = await db.Vacancies.ToListAsync();
                return Results.Ok(vacancies);
            });

            // GET /api/vacancies/stats — 
            app.MapGet("/api/vacancies/stats", async (AppDbContext db) =>
            {
                var stats = await db.Vacancies
                    .Select(v => new
                    {
                        vacancyId = v.Id,
                        position = v.Position,
                        company = v.Company,
                        applicationsCount = v.Applications.Count
                    })
                    .ToListAsync();

                return Results.Ok(stats);
            });

            // GET /api/vacancies/{id}
            app.MapGet("/api/vacancies/{id:int}", async (int id, AppDbContext db) =>
            {
                var vacancy = await db.Vacancies.FindAsync(id);
                if (vacancy == null)
                {
                    return Results.NotFound(new { error = "Вакансии с таким айди не найдено" });
                }
                return Results.Ok(vacancy);
            });

            // POST /api/vacancies
            app.MapPost("/api/vacancies", async (CreateVacancyDto? dto, AppDbContext db) =>
            {
                if (dto == null)
                {
                    return Results.BadRequest(new { error = "Тело запроса обязательно", field = "body" });
                }

                if (string.IsNullOrWhiteSpace(dto.Position))
                {
                    return Results.BadRequest(new { error = "Поле должности является обязательным", field = "position" });
                }

                if (string.IsNullOrWhiteSpace(dto.Company))
                {
                    return Results.BadRequest(new { error = "Поле компании является обязательным", field = "company" });
                }

                if (dto.Salary < 0)
                {
                    return Results.BadRequest(new { error = "Зарплата не может быть отрицательной", field = "salary" });
                }

                var vacancy = new Vacancy(dto.Position, dto.Company, dto.Salary, dto.IsOpen);
                db.Vacancies.Add(vacancy);
                await db.SaveChangesAsync();

                return Results.Created($"/api/vacancies/{vacancy.Id}", vacancy);
            });

            // GET /api/vacancies/{id}/applications
            app.MapGet("/api/vacancies/{id}/applications", async (int id, AppDbContext db) =>
            {
                var vacancyExists = await db.Vacancies.AnyAsync(v => v.Id == id);

                if (!vacancyExists)
                {
                    return Results.NotFound(new { error = "Вакансия не найдена" });
                }

                var applications = await db.Applications
                    .Where(a => a.AppliedVacancyId == id)
                    .ToListAsync();

                return Results.Ok(applications);
            });

            // POST /api/vacancies/{id}/applications
            app.MapPost("/api/vacancies/{id}/applications", async (int id, CreateApplicationDto? dto, AppDbContext db) =>
            {

                if (dto == null)
                {
                    return Results.BadRequest(new { error = "Тело запроса обязательно", field = "body" });
                }


                var vacancy = await db.Vacancies.FindAsync(id);

                if (vacancy == null)
                {
                    return Results.NotFound(new { error = "Вакансия не найдена" });
                }

                if (!vacancy.IsOpen)
                {
                    return Results.Conflict(new { error = "Нельзя откликнуться на закрытую вакансию" });
                }

                bool alreadyApplied = await db.Applications
                    .AnyAsync(a => a.AppliedVacancyId == id && a.Email == dto.Email);
                if (alreadyApplied)
                {
                    return Results.Conflict(new { error = "Вы уже откликались на эту вакансию с этим email" });
                }

                if (string.IsNullOrWhiteSpace(dto.Name))
                {
                    return Results.BadRequest(new { error = "Поле Name обязательно", field = "name" });
                }

                if (string.IsNullOrWhiteSpace(dto.Email) || !dto.Email.Contains("@"))
                {
                    return Results.BadRequest(new { error = "Некорректный Email", field = "email" });
                }

                var application = new Application(dto.Name, dto.Email, dto.Letter, id);
                db.Applications.Add(application);

                vacancy.CountOfApplications++;
                await db.SaveChangesAsync();

                return Results.Created($"/api/vacancies/{id}/applications/{application.Id}", application);
            });

            // PATCH /api/vacancies/{id}
            app.MapPatch("/api/vacancies/{id}", async (int id, UpdateVacancyDto? dto, AppDbContext db) =>
            {
                if (dto == null)
                {
                    return Results.BadRequest(new { error = "Тело запроса обязательно", field = "body" });
                }

                var vacancy = await db.Vacancies.FindAsync(id);
                if (vacancy == null)
                {
                    return Results.NotFound(new { error = "Вакансия не найдена" });
                }

                if (dto.Position != null && string.IsNullOrWhiteSpace(dto.Position))
                {
                    return Results.BadRequest(new { error = "Поле Position не может быть пустым", field = "position" });
                }
                if (dto.Company != null && string.IsNullOrWhiteSpace(dto.Company))
                {
                    return Results.BadRequest(new { error = "Поле Company не может быть пустым", field = "company" });
                }
                if (dto.Salary != null && dto.Salary < 0)
                {
                    return Results.BadRequest(new { error = "Зарплата не может быть отрицательной", field = "salary" });
                }

                vacancy.Update(dto.Position, dto.Company, dto.Salary, dto.IsOpen);
                await db.SaveChangesAsync();

                return Results.Ok(vacancy);
            });

            // DELETE /api/vacancies/{id}
            app.MapDelete("/api/vacancies/{id}", async (int id, AppDbContext db) =>
            {
                var vacancy = await db.Vacancies.FindAsync(id);
                if (vacancy == null)
                {
                    return Results.NotFound(new { error = "Вакансия не найдена" });
                }

                db.Vacancies.Remove(vacancy);
                await db.SaveChangesAsync();

                return Results.NoContent();
            });

            // DELETE /api/vacancies/{vacancyId}/applications/{applicationId}
            app.MapDelete("/api/vacancies/{vacancyId}/applications/{applicationId}", async (int vacancyId, int applicationId, AppDbContext db) =>
            {
                var application = await db.Applications
                    .FirstOrDefaultAsync(a => a.Id == applicationId && a.AppliedVacancyId == vacancyId);

                if (application == null)
                {
                    return Results.NotFound(new { error = "Отклик не найден" });
                }

                db.Applications.Remove(application);

                var vacancy = await db.Vacancies.FindAsync(vacancyId);
                if (vacancy != null && vacancy.CountOfApplications > 0)
                {
                    vacancy.CountOfApplications--;
                }

                await db.SaveChangesAsync();

                return Results.NoContent();
            });

            app.Run();
        }
    }
}