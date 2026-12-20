import React from 'react';
import titleCase from 'Utilities/String/titleCase';
import translate from 'Utilities/String/translate';

interface TagDetailsDelayProfileProps {
  preferredProtocol: string;
  enableUsenet: boolean;
  enableTorrent: boolean;
  usenetDelay: number;
  torrentDelay: number;
  enableDirectDownload: boolean;
  directDownloadDelay: number;
}

function TagDetailsDelayProfile({
  preferredProtocol,
  enableUsenet,
  enableTorrent,
  usenetDelay,
  torrentDelay,
  enableDirectDownload,
  directDownloadDelay,
}: TagDetailsDelayProfileProps) {
  return (
    <div>
      <div>
        {!enableUsenet && !enableTorrent
          ? translate('OnlyDirectDownload')
          : titleCase(translate('DelayProfileProtocol', { preferredProtocol }))}
      </div>

      <div>
        {enableUsenet
          ? translate('UsenetDelayTime', { usenetDelay })
          : translate('UsenetDisabled')}
      </div>

      <div>
        {enableTorrent
          ? translate('TorrentDelayTime', { torrentDelay })
          : translate('TorrentsDisabled')}
      </div>

      <div>
        {enableDirectDownload
          ? translate('DirectDownloadDelayTime', { directDownloadDelay })
          : translate('DirectDownloadDisabled')}
      </div>
    </div>
  );
}

export default TagDetailsDelayProfile;
