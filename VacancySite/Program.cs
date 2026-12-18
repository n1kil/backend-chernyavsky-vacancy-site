using DotNetEnv;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using VacancySite.Data;
using VacancySite.Models;

namespace VacancySite
{
    public class Program
    {
        public static async Task Main(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);

            Env.Load();
            var connectionString = Environment.GetEnvironmentVariable("DATABASE_URL");

            if (string.IsNullOrEmpty(connectionString))
            {
                throw new Exception("DATABASE_URL не найден в .env");
            }

            builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString));

            var jwtSecret = Environment.GetEnvironmentVariable("JWT_SECRET");
            var jwtLifetime = int.Parse(Environment.GetEnvironmentVariable("JWT_LIFETIME_MINUTES") ?? "60");

            builder.Services.AddAuthentication("Bearer").AddJwtBearer("Bearer", options =>
            {
                options.TokenValidationParameters = new()
                {
                    ValidateIssuer = false,
                    ValidateAudience = false,
                    ValidateLifetime = true,                 
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                    ClockSkew = TimeSpan.Zero
                };
            });


            

            var app = builder.Build();

            app.Use(async (context, next) =>
            {
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["Content-Security-Policy"] =
                    "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";
                await next();
            });

            app.UseDefaultFiles();
            app.UseStaticFiles();

            using (var scope = app.Services.CreateScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                var adminLogin = Environment.GetEnvironmentVariable("ADMIN_LOGIN");
                var adminPass = Environment.GetEnvironmentVariable("ADMIN_PASSWORD");
                if (!string.IsNullOrWhiteSpace(adminLogin) && !string.IsNullOrWhiteSpace(adminPass)
                    && !await db.Users.AnyAsync(u => u.Login == adminLogin))
                {
                    db.Users.Add(new User
                    {
                        Login = adminLogin,
                        PasswordHash = BCrypt.Net.BCrypt.HashPassword(adminPass),
                        Role = "admin"
                    });
                    await db.SaveChangesAsync();
                }
            }

            app.Use(async (context, next) =>
            {
                context.Response.Headers["X-Content-Type-Options"] = "nosniff";
                context.Response.Headers["Content-Security-Policy"] =  "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; object-src 'none'; base-uri 'none'; frame-ancestors 'none'";

                var path = context.Request.Path.Value ?? "";
                var method = context.Request.Method;

                bool isWrite = method is "POST" or "PATCH" or "PUT" or "DELETE";
                bool isPublic = path.StartsWith("/auth/") || path == "/health";
                bool needsAuth = isWrite && !isPublic;

                var header = context.Request.Headers.Authorization.ToString();

                if (header.StartsWith("Bearer "))
                {
                    var result = await context.AuthenticateAsync("Bearer");
                    if (result.Succeeded)
                    {
                        var idStr = result.Principal?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                        if (int.TryParse(idStr, out var uid))
                        {
                            var db = context.RequestServices.GetRequiredService<AppDbContext>();
                            var user = await db.Users.FindAsync(uid);
                            if (user is not null)
                                context.Items["User"] = user;
                        }
                    }
                    else if (needsAuth)
                    {
                        context.Response.StatusCode = 401;
                        return;
                    }
                }
                else if (header.StartsWith("Basic "))
                {
                    try
                    {
                        var raw = Encoding.UTF8.GetString(Convert.FromBase64String(header["Basic ".Length..]));
                        var sep = raw.IndexOf(':');
                        if (sep >= 0)
                        {
                            var login = raw[..sep];
                            var password = raw[(sep + 1)..];

                            var db = context.RequestServices.GetRequiredService<AppDbContext>();
                            var user = await db.Users.FirstOrDefaultAsync(u => u.Login == login);

                            if (user is not null && BCrypt.Net.BCrypt.Verify(password, user.PasswordHash))
                            {
                                context.Items["User"] = user;
                            }
                            else if (needsAuth)
                            {
                                context.Response.StatusCode = 401;
                                return;
                            }
                        }
                        else if (needsAuth)
                        {
                            context.Response.StatusCode = 401;
                            return;
                        }
                    }
                    catch
                    {
                        if (needsAuth)
                        {
                            context.Response.StatusCode = 401;
                            return;
                        }
                    }
                }
                else if (needsAuth)
                {
                    context.Response.StatusCode = 401;
                    return;
                }

                if ((method is "PATCH" or "DELETE") && path.StartsWith("/api/vacancies/"))
                {
                    var user = context.Items["User"] as User;
                    if (user is null)
                    {
                        context.Response.StatusCode = 401;
                        return;
                    }

                    var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3 && int.TryParse(parts[2], out var vid))
                    {
                        var db = context.RequestServices.GetRequiredService<AppDbContext>();
                        var vacancy = await db.Vacancies.FindAsync(vid);
                        if (vacancy is not null && vacancy.OwnerId != user.Id && user.Role != "admin")
                        {
                            context.Response.StatusCode = 403;
                            return;
                        }
                    }
                }

                await next();
            });

            var loginAttempts = new System.Collections.Concurrent.ConcurrentDictionary<string, List<DateTime>>();

            var sseSubscribers = new System.Collections.Concurrent.ConcurrentBag<System.Threading.Channels.Channel<string>>();

            void NotifyVacanciesChanged(string text)
            {
                foreach (var ch in sseSubscribers)
                    ch.Writer.TryWrite(text);
            }

            app.MapPost("/auth/login", async (LoginDto dto, AppDbContext db) =>
            {
                var key = dto.Login;
                var now = DateTime.UtcNow;
                var list = loginAttempts.GetOrAdd(key, _ => new List<DateTime>());
                lock (list)
                {
                    list.RemoveAll(t => (now - t).TotalSeconds > 60); 
                    if (list.Count >= 5) return Results.StatusCode(429);
                }

                var user = await db.Users.FirstOrDefaultAsync(u => u.Login == dto.Login);
                if (user is null || !BCrypt.Net.BCrypt.Verify(dto.Password, user.PasswordHash))
                {
                    lock (list) list.Add(now);                         
                    return Results.Unauthorized();
                }

                loginAttempts.TryRemove(key, out _);

                var token = new JwtSecurityToken(
                    claims: new[]
                    {
                        new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
                        new Claim(ClaimTypes.Name, user.Login),
                        new Claim(ClaimTypes.Role, user.Role)
                    },
                    expires: DateTime.UtcNow.AddMinutes(jwtLifetime),
                    signingCredentials: new SigningCredentials(
                        new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret)),
                        SecurityAlgorithms.HmacSha256));

                return Results.Ok(new { access_token = new JwtSecurityTokenHandler().WriteToken(token) });
            });


            app.MapPost("/auth/register", async (RegisterDto dto, AppDbContext db) =>
            {
                if (string.IsNullOrWhiteSpace(dto.Login) || string.IsNullOrWhiteSpace(dto.Password))
                    return Results.BadRequest(new { error = "Login и Password обязательны" });

                if (await db.Users.AnyAsync(u => u.Login == dto.Login))
                    return Results.Conflict(new { error = "Пользователь с таким логином уже существует" });

                var user = new User
                {
                    Login = dto.Login,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
                    Role = "user"                       
                };
                db.Users.Add(user);
                await db.SaveChangesAsync();

                return Results.Created("/auth/me", new { user.Id, user.Login });
            });

            app.MapGet("/auth/me", (HttpContext ctx) =>
            {
                var user = ctx.Items["User"] as User;
                if (user is null) return Results.Unauthorized();
                return Results.Ok(new { user.Id, user.Login, user.Role });   
            });




            app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

            app.MapGet("/api/vacancies", async (AppDbContext db) =>
            {
                var vacancies = await db.Vacancies.ToListAsync();
                return Results.Ok(vacancies);
            });

            app.MapGet("/api/events", async (HttpContext ctx, CancellationToken ct) =>
            {
                ctx.Response.Headers.ContentType = "text/event-stream";
                ctx.Response.Headers.CacheControl = "no-cache";
                ctx.Response.Headers["X-Accel-Buffering"] = "no";

                await ctx.Response.WriteAsync(": connected\n\n", ct);
                await ctx.Response.Body.FlushAsync(ct);

                var ch = System.Threading.Channels.Channel.CreateUnbounded<string>();
                sseSubscribers.Add(ch);
                try
                {
                    await foreach (var msg in ch.Reader.ReadAllAsync(ct))
                    {
                        await ctx.Response.WriteAsync($"data: {msg}\n\n", ct);
                        await ctx.Response.Body.FlushAsync(ct);
                    }
                }
                finally
                {
                    sseSubscribers.TryTake(out _);
                }
            });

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

            app.MapGet("/api/vacancies/{id:int}", async (int id, AppDbContext db) =>
            {
                var vacancy = await db.Vacancies.FindAsync(id);
                if (vacancy == null)
                {
                    return Results.NotFound(new { error = "Вакансии с таким айди не найдено" });
                }
                return Results.Ok(vacancy);
            });

            app.MapPost("/api/vacancies", async (CreateVacancyDto? dto, HttpContext ctx, AppDbContext db) =>
            {
                var user = ctx.Items["User"] as User;
                if (user is null) return Results.Unauthorized();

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

                var vacancy = new Vacancy(dto.Position, dto.Company, dto.Salary, dto.IsOpen)
                {
                    OwnerId = user.Id              
                };
                db.Vacancies.Add(vacancy);
                await db.SaveChangesAsync();

                NotifyVacanciesChanged(vacancy.Position);

                return Results.Created($"/api/vacancies/{vacancy.Id}", vacancy);
            });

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

                NotifyVacanciesChanged(vacancy.Position);

                return Results.Ok(vacancy);
            });

            app.MapDelete("/api/vacancies/{id}", async (int id, AppDbContext db) =>
            {
                var vacancy = await db.Vacancies.FindAsync(id);
                if (vacancy == null)
                {
                    return Results.NotFound(new { error = "Вакансия не найдена" });
                }

                db.Vacancies.Remove(vacancy);
                await db.SaveChangesAsync();

                NotifyVacanciesChanged("deleted");

                return Results.NoContent();
            });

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