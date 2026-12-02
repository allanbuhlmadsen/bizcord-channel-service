namespace ChannelService.Secrets;

// Decides where the messaging credentials come from. The source is named in
// configuration rather than inferred from what happens to be set, so a missing
// or misspelt value stops the service instead of quietly picking the other one.
//
// Vault is the source under Docker Compose. In Kubernetes the platform supplies
// them: the RabbitMQ cluster operator generates the credentials and stores them
// in a Secret, which the Deployment projects into the environment. Neither
// source puts the credentials in version control, which is what week 45 was for.
public static class MessagingCredentialsReader
{
    private const string VaultSource = "Vault";
    private const string ConfigurationSource = "Configuration";

    public static MessagingCredentials Read(IConfiguration configuration)
    {
        var source = configuration["Messaging:CredentialsSource"]
            ?? throw new InvalidOperationException(
                "Messaging:CredentialsSource is not configured. "
                + $"Set it to '{VaultSource}' or '{ConfigurationSource}'.");

        if (string.Equals(source, VaultSource, StringComparison.OrdinalIgnoreCase))
        {
            return VaultSecretReader.ReadMessagingCredentials(configuration);
        }

        if (string.Equals(source, ConfigurationSource, StringComparison.OrdinalIgnoreCase))
        {
            return ReadFromConfiguration(configuration);
        }

        throw new InvalidOperationException(
            $"Messaging:CredentialsSource is '{source}'. "
            + $"It must be '{VaultSource}' or '{ConfigurationSource}'.");
    }

    private static MessagingCredentials ReadFromConfiguration(IConfiguration configuration)
    {
        var username = configuration["Messaging:Username"]
            ?? throw new InvalidOperationException(
                "Messaging:Username is not configured, and the credentials source is "
                + $"'{ConfigurationSource}'.");

        var password = configuration["Messaging:Password"]
            ?? throw new InvalidOperationException(
                "Messaging:Password is not configured, and the credentials source is "
                + $"'{ConfigurationSource}'.");

        return new MessagingCredentials(username, password);
    }
}