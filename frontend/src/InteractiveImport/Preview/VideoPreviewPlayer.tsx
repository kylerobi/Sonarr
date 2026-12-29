import type Hls from 'hls.js';
import React, { useEffect, useRef } from 'react';
import getQueryPath from 'Utilities/Fetch/getQueryPath';
import getQueryString from 'Utilities/Fetch/getQueryString';

const RETRY = { maxNumRetry: 1, retryDelayMs: 1000, maxRetryDelayMs: 1000 };

// 'part' when the video plays but can't continue from where it is
export type PlaybackError = 'all' | 'part' | null;

interface VideoPreviewPlayerProps {
  className?: string;
  path: string;
  onErrorChange(error: PlaybackError): void;
}

function VideoPreviewPlayer({
  className,
  path,
  onErrorChange,
}: VideoPreviewPlayerProps) {
  const videoRef = useRef<HTMLVideoElement>(null);

  useEffect(() => {
    const video = videoRef.current;

    if (!video) {
      return undefined;
    }

    const source =
      getQueryPath('/manualimport/preview/playlist.m3u8') +
      getQueryString({ path, apikey: window.Sonarr.apiKey });

    let hls: Hls | null = null;
    let isClosed = false;
    let hasStopped = false;

    const handleFailure = () => {
      onErrorChange('all');
    };

    // Another part of a damaged or unfinished file may still play
    const handleSeeking = () => {
      if (hls && hasStopped) {
        hasStopped = false;
        onErrorChange(null);
        hls.startLoad(video.currentTime);
      }
    };

    const start = async () => {
      const { default: HlsPlayer } = await import('hls.js/light');

      if (isClosed) {
        return;
      }

      if (!HlsPlayer.isSupported()) {
        // Safari on older iPhones plays the playlist by itself
        video.addEventListener('error', handleFailure);
        video.src = source;
        return;
      }

      hls = new HlsPlayer({
        // The server converts the video as it plays, so don't ask for much more than is watched
        maxBufferLength: 18,
        maxMaxBufferLength: 18,
        backBufferLength: 60,
        // Large files can take a while to convert
        fragLoadPolicy: {
          default: {
            maxTimeToFirstByteMs: 130000,
            maxLoadTimeMs: 150000,
            timeoutRetry: RETRY,
            errorRetry: RETRY,
          },
        },
      });

      hls.on(HlsPlayer.Events.ERROR, (_event, data) => {
        if (!data.fatal) {
          return;
        }

        if (
          data.type === HlsPlayer.ErrorTypes.NETWORK_ERROR &&
          video.readyState > 0
        ) {
          hasStopped = true;
          onErrorChange('part');
        } else {
          onErrorChange('all');
        }
      });

      video.addEventListener('seeking', handleSeeking);
      hls.loadSource(source);
      hls.attachMedia(video);
    };

    start().catch(() => {
      if (!isClosed) {
        handleFailure();
      }
    });

    return () => {
      isClosed = true;
      video.removeEventListener('error', handleFailure);
      video.removeEventListener('seeking', handleSeeking);

      if (hls) {
        hls.destroy();
      } else {
        // Stops the browser from loading more of it
        video.removeAttribute('src');
        video.load();
      }
    };
  }, [path, onErrorChange]);

  return (
    <video
      ref={videoRef}
      className={className}
      autoPlay={true}
      controls={true}
      playsInline={true}
    />
  );
}

export default VideoPreviewPlayer;
