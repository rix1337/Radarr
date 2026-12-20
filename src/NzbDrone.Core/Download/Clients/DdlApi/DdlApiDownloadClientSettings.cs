using FluentValidation;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Download.Clients.DdlApi
{
    public class DdlApiDownloadClientSettingsValidator : AbstractValidator<DdlApiDownloadClientSettings>
    {
        public DdlApiDownloadClientSettingsValidator()
        {
            RuleFor(c => c.Host).ValidHost();
            RuleFor(c => c.Port).InclusiveBetween(1, 65535);
            RuleFor(c => c.UrlBase).ValidUrlBase().When(c => c.UrlBase.IsNotNullOrWhiteSpace());
            RuleFor(c => c.ApiPath).ValidUrlBase(DdlApiConnection.DefaultApiPath).When(c => c.ApiPath.IsNotNullOrWhiteSpace());
            RuleFor(c => c.ApiKey).NotEmpty();
            RuleFor(c => c.MovieCategory).NotEmpty();
        }
    }

    public class DdlApiDownloadClientSettings : DownloadClientSettingsBase<DdlApiDownloadClientSettings>
    {
        private static readonly DdlApiDownloadClientSettingsValidator Validator = new();

        public DdlApiDownloadClientSettings()
        {
            Host = "localhost";
            Port = 8080;
            ApiPath = DdlApiConnection.DefaultApiPath;
            MovieCategory = "movies";
        }

        [FieldDefinition(0, Label = "Host", Type = FieldType.Textbox)]
        public string Host { get; set; }

        [FieldDefinition(1, Label = "Port", Type = FieldType.Textbox)]
        public int Port { get; set; }

        [FieldDefinition(2, Label = "UseSsl", Type = FieldType.Checkbox, HelpText = "DownloadClientSettingsUseSslHelpText")]
        [FieldToken(TokenField.HelpText, "UseSsl", "clientName", "DDL API")]
        public bool UseSsl { get; set; }

        [FieldDefinition(3, Label = "UrlBase", Type = FieldType.Textbox, Advanced = true, HelpText = "DownloadClientSettingsUrlBaseHelpText")]
        [FieldToken(TokenField.HelpText, "UrlBase", "clientName", "DDL API")]
        [FieldToken(TokenField.HelpText, "UrlBase", "url", "http://[host]:[port]/[urlBase]/api/v1")]
        public string UrlBase { get; set; }

        [FieldDefinition(4, Label = "DownloadClientDdlApiSettingsApiPath", Type = FieldType.Textbox, Advanced = true, HelpText = "DownloadClientDdlApiSettingsApiPathHelpText")]
        [FieldToken(TokenField.HelpText, "DownloadClientDdlApiSettingsApiPath", "url", DdlApiConnection.DefaultApiPath)]
        public string ApiPath { get; set; }

        [FieldDefinition(5, Label = "ApiKey", Type = FieldType.Textbox, Privacy = PrivacyLevel.ApiKey)]
        public string ApiKey { get; set; }

        [FieldDefinition(6, Label = "Category", Type = FieldType.Textbox, HelpText = "DownloadClientDdlApiSettingsCategoryHelpText")]
        public string MovieCategory { get; set; }

        public override NzbDroneValidationResult Validate()
        {
            return new NzbDroneValidationResult(Validator.Validate(this));
        }
    }
}
