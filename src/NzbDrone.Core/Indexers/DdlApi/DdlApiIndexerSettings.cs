using System;
using System.Collections.Generic;
using Equ;
using FluentValidation;
using NzbDrone.Common.Extensions;
using NzbDrone.Core.Annotations;
using NzbDrone.Core.Download.Clients.DdlApi;
using NzbDrone.Core.Languages;
using NzbDrone.Core.Validation;

namespace NzbDrone.Core.Indexers.DdlApi
{
    public class DdlApiIndexerSettingsValidator : AbstractValidator<DdlApiIndexerSettings>
    {
        public DdlApiIndexerSettingsValidator()
        {
            RuleFor(c => c.BaseUrl).ValidRootUrl();
            RuleFor(c => c.ApiPath).ValidUrlBase(DdlApiConnection.DefaultApiPath).When(c => c.ApiPath.IsNotNullOrWhiteSpace());
            RuleFor(c => c.ApiKey).NotEmpty();
            RuleFor(c => c.Categories).NotEmpty();
        }
    }

    public class DdlApiIndexerSettings : PropertywiseEquatable<DdlApiIndexerSettings>, IIndexerSettings
    {
        public const int MovieCategory = 2000;

        private static readonly DdlApiIndexerSettingsValidator Validator = new();

        public DdlApiIndexerSettings()
        {
            ApiPath = DdlApiConnection.DefaultApiPath;
            Categories = new[] { MovieCategory };
            MultiLanguages = Array.Empty<int>();
            FailDownloads = Array.Empty<int>();
        }

        [FieldDefinition(0, Label = "URL", HelpText = "IndexerDdlApiSettingsUrlHelpText")]
        public string BaseUrl { get; set; }

        [FieldDefinition(1, Label = "IndexerSettingsApiPath", HelpText = "IndexerSettingsApiPathHelpText", Advanced = true)]
        [FieldToken(TokenField.HelpText, "IndexerSettingsApiPath", "url", DdlApiConnection.DefaultApiPath)]
        public string ApiPath { get; set; }

        [FieldDefinition(2, Label = "ApiKey", Privacy = PrivacyLevel.ApiKey)]
        public string ApiKey { get; set; }

        [FieldDefinition(3, Label = "IndexerSettingsCategories", Type = FieldType.Select, SelectOptionsProviderAction = "ddlApiCategories", HelpText = "IndexerDdlApiSettingsCategoriesHelpText")]
        public IEnumerable<int> Categories { get; set; }

        [FieldDefinition(4, Type = FieldType.Select, SelectOptions = typeof(RealLanguageFieldConverter), Label = "IndexerSettingsMultiLanguageRelease", HelpText = "IndexerSettingsMultiLanguageReleaseHelpText", Advanced = true)]
        public IEnumerable<int> MultiLanguages { get; set; }

        [FieldDefinition(5, Type = FieldType.Select, SelectOptions = typeof(FailDownloads), Label = "IndexerSettingsFailDownloads", HelpText = "IndexerSettingsFailDownloadsHelpText", Advanced = true)]
        public IEnumerable<int> FailDownloads { get; set; }

        public NzbDroneValidationResult Validate()
        {
            return new NzbDroneValidationResult(Validator.Validate(this));
        }
    }
}
