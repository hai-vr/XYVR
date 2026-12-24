import {type NamedAppType} from "./CoreTypes.ts";

export const ConnectorType =
{
    Offline: 'Offline',
    ResoniteAPI: 'ResoniteAPI',
    VRChatAPI: 'VRChatAPI',
    ChilloutVRAPI: 'ChilloutVRAPI',
    ClusterAPI: 'ClusterAPI',
    GenericServerViewer: 'GenericServerViewer'
} as const;

export type ConnectorTypeType = typeof ConnectorType[keyof typeof ConnectorType];

export const RefreshMode =
{
    ManualUpdatesOnly: 'ManualUpdatesOnly',
    ContinuousLightUpdates: 'ContinuousLightUpdates',
    ContinuousFullUpdates: 'ContinuousFullUpdates',
} as const;

export type RefreshModeType = typeof RefreshMode[keyof typeof RefreshMode];

export const LiveMode =
{
    NoLiveFunction: 'NoLiveFunction',
    OnlyInGameStatus: 'OnlyInGameStatus',
    FullStatus: 'FullStatus',
} as const;

export type LiveModeType = typeof LiveMode[keyof typeof LiveMode];

export interface FrontConnector {
    guid: string;
    displayName: string;
    type: ConnectorTypeType;
    refreshMode: RefreshModeType;
    liveMode: LiveModeType;
    account?: FrontConnectorAccount;

    isLoggedIn?: boolean;
    /** Server viewer connections only. */
    servers?: string[];
    /** Not null for a server file connection. Empty while no path is set. */
    serverFile?: string;
    serverFileApps?: string[];
    serverFileProblem?: string;
    /** Null or absent accepts thumbnails from any host. */
    thumbnailHosts?: string[];
}

export interface FrontConnectorAccount {
    namedApp: NamedAppType;
    qualifiedAppName: string;

    inAppIdentifier: string;
    inAppDisplayName: string;
}

/** Bytes sent and received during the latest periods. */
export interface FrontNetworkUsage {
    lastMinute: number;
    last5Minutes: number;
    lastHour: number;
    lastDay: number;
}

export interface FrontProgressTracker {
    name: string;
    accomplished: number;
    total: number;
}