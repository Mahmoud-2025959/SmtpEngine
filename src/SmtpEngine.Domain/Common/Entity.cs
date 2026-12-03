namespace SmtpEngine.Domain.Common;

/// <summary>Base type for every persisted entity: identity + audit timestamps (UTC).</summary>
public abstract class Entity
{
    protected Entity()
    {
    }

    protected Entity(Guid id, DateTime createdAtUtc)
    {
        Id = id;
        CreatedAtUtc = createdAtUtc;
        UpdatedAtUtc = createdAtUtc;
    }

    public Guid Id { get; private set; }

    public DateTime CreatedAtUtc { get; private set; }

    public DateTime UpdatedAtUtc { get; private set; }

    protected void Touch(DateTime nowUtc) => UpdatedAtUtc = nowUtc;
}
