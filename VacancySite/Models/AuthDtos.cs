namespace VacancySite.Models
{
    public record RegisterDto(string Login, string Password);
    public record LoginDto(string Login, string Password);
}
