namespace FreeSpace.Domain.Users;

/// <summary>Discriminator for the User inheritance hierarchy (stored in users.user_type).</summary>
public enum UserType
{
    Instructor = 1,
    Admin = 2,
}

/// <summary>Academic title of an <see cref="Instructor"/> (Doctor or Teaching Assistant).</summary>
public enum InstructorTitle
{
    Doctor = 1,
    TeachingAssistant = 2,
}
