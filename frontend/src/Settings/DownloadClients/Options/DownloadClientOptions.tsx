import React, { useCallback, useEffect } from 'react';
import Alert from 'Components/Alert';
import FieldSet from 'Components/FieldSet';
import Form from 'Components/Form/Form';
import FormInput from 'Components/Form/FormInput';
import FormInputHelpText from 'Components/Form/FormInputHelpText';
import FormLabel from 'Components/Form/FormLabel';
import FormRow from 'Components/Form/FormRow';
import { EnhancedSelectInputValue } from 'Components/Form/Select/EnhancedSelectInput';
import LoadingIndicator from 'Components/Loading/LoadingIndicator';
import { inputTypes, kinds } from 'Helpers/Props';
import { useShowAdvancedSettings } from 'Settings/advancedSettingsStore';
import { InputChanged } from 'typings/inputs';
import {
  OnChildStateChange,
  SetChildSave,
} from 'typings/Settings/SettingsState';
import translate from 'Utilities/String/translate';
import { useManageDownloadClientSettings } from './useDownloadClientSettings';

const multiSeasonPackPreferenceOptions: EnhancedSelectInputValue<string>[] = [
  {
    key: 'onlyWhenNoSeasonRelease',
    get value() {
      return translate('MultiSeasonPackOnlyWhenNoSeasonRelease');
    },
  },
  {
    key: 'preferSeasonReleases',
    get value() {
      return translate('MultiSeasonPackPreferSeasonReleases');
    },
  },
  {
    key: 'preferFewestPacks',
    get value() {
      return translate('MultiSeasonPackPreferFewestPacks');
    },
  },
  {
    key: 'preferMultiSeasonPacks',
    get value() {
      return translate('MultiSeasonPackPreferMultiSeasonPacks');
    },
  },
];

const multiSeasonPackPreferenceHelpTextKeys: Record<string, string> = {
  preferSeasonReleases: 'MultiSeasonPackPreferSeasonReleasesHelpText',
  onlyWhenNoSeasonRelease: 'MultiSeasonPackOnlyWhenNoSeasonReleaseHelpText',
  preferFewestPacks: 'MultiSeasonPackPreferFewestPacksHelpText',
  preferMultiSeasonPacks: 'MultiSeasonPackPreferMultiSeasonPacksHelpText',
};

interface DownloadClientOptionsProps {
  setChildSave: SetChildSave;
  onChildStateChange: OnChildStateChange;
}

function DownloadClientOptions({
  setChildSave,
  onChildStateChange,
}: DownloadClientOptionsProps) {
  const {
    isFetching,
    isFetched,
    isSaving,
    error,
    settings,
    hasSettings,
    hasPendingChanges,
    saveSettings,
    updateSetting,
  } = useManageDownloadClientSettings();

  const showAdvancedSettings = useShowAdvancedSettings();

  const handleInputChange = useCallback(
    ({ name, value }: InputChanged) => {
      // @ts-expect-error - InputChanged name/value are not typed as keyof DownloadClientSettingsModel
      updateSetting(name, value);
    },
    [updateSetting]
  );

  useEffect(() => {
    setChildSave(saveSettings);
  }, [saveSettings, setChildSave]);

  useEffect(() => {
    onChildStateChange({
      isSaving,
      hasPendingChanges,
    });
  }, [hasPendingChanges, isSaving, onChildStateChange]);

  return (
    <div>
      {isFetching ? <LoadingIndicator /> : null}

      {!isFetching && error ? (
        <Alert kind={kinds.DANGER}>
          {translate('DownloadClientOptionsLoadError')}
        </Alert>
      ) : null}

      {hasSettings && isFetched && !error ? (
        <FieldSet
          legend={translate('CompletedDownloadHandling')}
          caption={translate('CompletedDownloadHandlingCaption')}
        >
          <Form>
            <FormRow advancedSettings={showAdvancedSettings} isAdvanced={true}>
              <FormLabel>{translate('Enable')}</FormLabel>

              <FormInputHelpText
                text={translate('EnableCompletedDownloadHandlingHelpText')}
              />

              <FormInput
                type={inputTypes.CHECK}
                name="enableCompletedDownloadHandling"
                onChange={handleInputChange}
                {...settings.enableCompletedDownloadHandling}
              />
            </FormRow>

            <FormRow>
              <FormLabel>{translate('AutoRedownloadFailed')}</FormLabel>

              <FormInputHelpText
                text={translate('AutoRedownloadFailedHelpText')}
              />

              <FormInput
                type={inputTypes.CHECK}
                name="autoRedownloadFailed"
                onChange={handleInputChange}
                {...settings.autoRedownloadFailed}
              />
            </FormRow>

            {settings.autoRedownloadFailed.value ? (
              <FormRow>
                <FormLabel>
                  {translate('AutoRedownloadFailedFromInteractiveSearch')}
                </FormLabel>

                <FormInputHelpText
                  text={translate(
                    'AutoRedownloadFailedFromInteractiveSearchHelpText'
                  )}
                />

                <FormInput
                  type={inputTypes.CHECK}
                  name="autoRedownloadFailedFromInteractiveSearch"
                  onChange={handleInputChange}
                  {...settings.autoRedownloadFailedFromInteractiveSearch}
                />
              </FormRow>
            ) : null}
          </Form>
        </FieldSet>
      ) : null}

      {hasSettings && isFetched && !error ? (
        <FieldSet
          legend={translate('MultiSeasonPacks')}
          caption={translate('MultiSeasonPacksCaption')}
        >
          <Form>
            <FormRow>
              <FormLabel>{translate('PartialMultiSeasonPacks')}</FormLabel>

              <FormInputHelpText
                text={translate('PartialMultiSeasonPacksHelpText')}
              />

              <FormInput
                type={inputTypes.CHECK}
                name="partialMultiSeasonPacks"
                onChange={handleInputChange}
                {...settings.partialMultiSeasonPacks}
              />
            </FormRow>

            {settings.partialMultiSeasonPacks.value ? (
              <FormRow>
                <FormLabel>{translate('MultiSeasonPackPreference')}</FormLabel>

                <FormInputHelpText
                  text={translate('MultiSeasonPackPreferenceHelpText')}
                />

                <div>
                  {multiSeasonPackPreferenceOptions.map(({ key, value }) => (
                    <FormInputHelpText
                      key={key}
                      text={`${value}: ${translate(
                        multiSeasonPackPreferenceHelpTextKeys[key]
                      )}`}
                    />
                  ))}
                </div>

                <FormInput
                  type={inputTypes.SELECT}
                  name="multiSeasonPackPreference"
                  values={multiSeasonPackPreferenceOptions}
                  onChange={handleInputChange}
                  {...settings.multiSeasonPackPreference}
                />
              </FormRow>
            ) : null}

            {settings.partialMultiSeasonPacks.value &&
            (settings.multiSeasonPackPreference.value === 'preferFewestPacks' ||
              settings.multiSeasonPackPreference.value ===
                'preferMultiSeasonPacks') ? (
              <FormRow>
                <FormLabel>
                  {translate('PreferMultiSeasonPacksOverQuality')}
                </FormLabel>

                <FormInputHelpText
                  text={translate('PreferMultiSeasonPacksOverQualityHelpText')}
                />

                <FormInput
                  type={inputTypes.CHECK}
                  name="preferMultiSeasonPacksOverQuality"
                  onChange={handleInputChange}
                  {...settings.preferMultiSeasonPacksOverQuality}
                />
              </FormRow>
            ) : null}

            {settings.partialMultiSeasonPacks.value ? (
              <FormRow>
                <FormLabel>{translate('ReuseMultiSeasonPacks')}</FormLabel>

                <FormInputHelpText
                  text={translate('ReuseMultiSeasonPacksHelpText')}
                />

                <FormInput
                  type={inputTypes.CHECK}
                  name="reuseMultiSeasonPacks"
                  onChange={handleInputChange}
                  {...settings.reuseMultiSeasonPacks}
                />
              </FormRow>
            ) : null}

            {settings.partialMultiSeasonPacks.value ? (
              <FormRow>
                <FormLabel>{translate('StopStartedDuplicateFiles')}</FormLabel>

                <FormInputHelpText
                  text={translate('StopStartedDuplicateFilesHelpText')}
                />

                <FormInput
                  type={inputTypes.CHECK}
                  name="stopStartedDuplicateFiles"
                  onChange={handleInputChange}
                  {...settings.stopStartedDuplicateFiles}
                />
              </FormRow>
            ) : null}

            <FormRow>
              <FormLabel>{translate('PreferSeasonPacksOverQuality')}</FormLabel>

              <FormInputHelpText
                text={translate('PreferSeasonPacksOverQualityHelpText')}
              />

              <FormInput
                type={inputTypes.CHECK}
                name="preferSeasonPacksOverQuality"
                onChange={handleInputChange}
                {...settings.preferSeasonPacksOverQuality}
              />
            </FormRow>

            <FormRow>
              <FormLabel>{translate('SearchSeasonForSingleEpisode')}</FormLabel>

              <FormInputHelpText
                text={translate('SearchSeasonForSingleEpisodeHelpText')}
              />

              <FormInput
                type={inputTypes.CHECK}
                name="searchSeasonForSingleEpisode"
                onChange={handleInputChange}
                {...settings.searchSeasonForSingleEpisode}
              />
            </FormRow>
          </Form>
        </FieldSet>
      ) : null}
    </div>
  );
}

export default DownloadClientOptions;
