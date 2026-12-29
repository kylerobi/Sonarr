import React from 'react';
import Modal from 'Components/Modal/Modal';
import { sizes } from 'Helpers/Props';
import VideoPreviewModalContent from './VideoPreviewModalContent';

interface VideoPreviewModalProps {
  isOpen: boolean;
  path: string;
  relativePath: string;
  onModalClose(): void;
}

function VideoPreviewModal(props: VideoPreviewModalProps) {
  const { isOpen, path, relativePath, onModalClose } = props;

  return (
    <Modal isOpen={isOpen} size={sizes.LARGE} onModalClose={onModalClose}>
      <VideoPreviewModalContent
        path={path}
        relativePath={relativePath}
        onModalClose={onModalClose}
      />
    </Modal>
  );
}

export default VideoPreviewModal;
