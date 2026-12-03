using Microsoft.Net.Http.Headers;

namespace RpdFos.Api.Infrastructure;

internal static class UploadForm
{
    public static async Task<(IFormCollection Form, IResult? Refusal)> ReadAsync(
        HttpRequest request, CancellationToken ct, long? maxRequestBytes = null)
    {
        if (maxRequestBytes is long limit && request.ContentLength > limit)
            return (FormCollection.Empty, TooLarge());
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var contentType)
            || !contentType.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            return (FormCollection.Empty, Invalid("Файлы загружаются в форме multipart/form-data."));

        try
        {
            return (await request.ReadFormAsync(ct), null);
        }
        catch (BadHttpRequestException e) when (e.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return (FormCollection.Empty, TooLarge());
        }
        catch (Exception e) when (!ct.IsCancellationRequested && e is InvalidDataException or IOException or BadHttpRequestException)
        {
            return (FormCollection.Empty, Invalid("Не удалось разобрать форму с файлами."));
        }
    }

    public static string FileName(IFormFile file) => Path.GetFileName(file.FileName.Replace('\\', '/'));

    public static bool HasValidMetadata(IFormFile file, string name) =>
        name.Length is > 0 and <= 500 && file.ContentType.Length <= 100;

    private static IResult Invalid(string detail) =>
        Results.Problem(statusCode: StatusCodes.Status422UnprocessableEntity, title: "Форма не принята", detail: detail);

    private static IResult TooLarge() =>
        Results.Problem(statusCode: StatusCodes.Status413PayloadTooLarge, title: "Размер запроса превышает допустимый");
}
