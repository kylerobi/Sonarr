import React, { useState } from 'react';
import Alert from 'Components/Alert';
import Button from 'Components/Link/Button';
import LoadingIndicator from 'Components/Loading/LoadingIndicator';
import ModalBody from 'Components/Modal/ModalBody';
import ModalContent from 'Components/Modal/ModalContent';
import ModalFooter from 'Components/Modal/ModalFooter';
import ModalHeader from 'Components/Modal/ModalHeader';
import useApiQuery from 'Helpers/Hooks/useApiQuery';
import { kinds } from 'Helpers/Props';
import getErrorMessage from 'Utilities/Object/getErrorMessage';
import translate from 'Utilities/String/translate';
import VideoPreviewPlayer, { PlaybackError } from './VideoPreviewPlayer';
import styles from './VideoPreviewModalContent.module.css';

interface VideoPreview {
  runTime: number;
}

interface VideoPreviewModalContentProps {
  path: string;
  relativePath: string;
  onModalClose(): void;
}

function VideoPreviewModalContent({
  path,
  relativePath,
  onModalClose,
}: VideoPreviewModalContentProps) {
  const [playbackError, setPlaybackError] = useState<PlaybackError>(null);

  // Checked first, a video player can't show why the server refused a file
  const { data, error } = useApiQuery<VideoPreview>({
    path: '/manualimport/preview',
    queryParams: { path },
    queryOptions: {
      gcTime: 0,
      retry: false,
      refetchOnWindowFocus: false,
    },
  });

  const errorMessage = error
    ? getErrorMessage(error, translate('VideoPreviewFailed')).replace(
        /^BadRequest: /,
        ''
      )
    : translate('VideoPreviewFailed');

  return (
    <ModalContent onModalClose={onModalClose}>
      <ModalHeader>{translate('VideoPreview')}</ModalHeader>

      <ModalBody>
        <div className={styles.path}>{relativePath}</div>

        {error || playbackError === 'all' ? (
          <Alert kind={kinds.DANGER}>{errorMessage}</Alert>
        ) : null}

        {playbackError === 'part' ? (
          <Alert className={styles.warning} kind={kinds.WARNING}>
            {translate('VideoPreviewPartFailed')}
          </Alert>
        ) : null}

        {!data && !error ? <LoadingIndicator /> : null}

        {data && playbackError !== 'all' ? (
          <VideoPreviewPlayer
            className={styles.video}
            path={path}
            onErrorChange={setPlaybackError}
          />
        ) : null}
      </ModalBody>

      <ModalFooter>
        <Button onPress={onModalClose}>{translate('Close')}</Button>
      </ModalFooter>
    </ModalContent>
  );
}

export default VideoPreviewModalContent;
