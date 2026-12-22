namespace CodeControl.Insight.Domain;

/// <summary>Regra de negócio violada. A mensagem é escrita para o usuário final e pode ser exibida na interface.</summary>
public class DomainException(string message) : Exception(message);

/// <summary>Erro de validação associado a um campo, para que a interface mostre a mensagem ao lado dele.</summary>
public sealed record FieldError(string Field, string Message);

public sealed class ValidationException(IReadOnlyList<FieldError> errors)
    : DomainException(string.Join(Environment.NewLine, errors.Select(e => e.Message)))
{
    public IReadOnlyList<FieldError> Errors { get; } = errors;
}
