import React from 'react';
import Label from 'Components/Label';
import DownloadProtocol from 'DownloadClient/DownloadProtocol';
import styles from './ProtocolLabel.css';

interface ProtocolLabelProps {
  protocol: DownloadProtocol;
}

const PROTOCOL_NAMES: Record<DownloadProtocol, string> = {
  usenet: 'nzb',
  torrent: 'torrent',
  directDownload: 'ddl',
  unknown: 'unknown',
};

function ProtocolLabel({ protocol }: ProtocolLabelProps) {
  const protocolName = PROTOCOL_NAMES[protocol];

  return <Label className={styles[protocol]}>{protocolName}</Label>;
}

export default ProtocolLabel;
