import {useEffect, useState} from 'react';
import Account from './Account.tsx';
import './Connector.css';
import '../InputFields.css';
import {TriangleAlert, X} from "lucide-react";
import {type FrontAccount, NamedApp} from "../types/CoreTypes.ts";
import {ConnectorType, type FrontConnector, type FrontConnectorAccount, type FrontNetworkUsage} from "../types/ConnectorTypes.ts";
import {type DebugFlags, DemonstrationMode, DISABLED_DEBUG_FLAGS} from "../types/DebugFlags.ts";
import {DotNetApi} from "../DotNetApi.ts";
import {
    type ConnectionAttemptResult,
    ConnectionAttemptResultType
} from "../types/ConnectionAttemptTypes.ts";
import {useTranslation} from "react-i18next";
import {_D2, formatBytes} from "../haiUtils.ts";

interface DeleteState {
    confirming: boolean;
    firstClick?: number;
}

interface ConnectorProps {
    connector: FrontConnector;
    /** Not there for connections which do not use the network. */
    networkUsage?: FrontNetworkUsage;
    onDeleteClick: (guid: string) => void;
    deleteState?: DeleteState;
    onConnectorUpdated: () => void;
    debugMode: DebugFlags;
    /** A data collection is running, so another one can't be started. */
    isCollectingData: boolean;
}

const Connector = ({ connector, networkUsage, onDeleteClick, deleteState, onConnectorUpdated, debugMode, isCollectingData } : ConnectorProps) => {
    const dotNetApi = new DotNetApi();
    const { t } = useTranslation();

    const [login, setLogin] = useState('');
    const [password, setPassword] = useState('');
    const [twoFactorCode, setTwoFactorCode] = useState('');
    const [isTwoFactorEmail, setIsTwoFactorEmail] = useState(false);
    const [stayLoggedIn, setStayLoggedIn] = useState(true);
    const [useAccessKey, setUseAccessKey] = useState(false);
    const [isInTwoFactorMode, setIsInTwoFactorMode] = useState(false);
    const [isRequestInProgress, setIsRequestInProgress] = useState(false);

    const virtualApp = connector.type === ConnectorType.VRChatAPI && NamedApp.VRChat
        || connector.type === ConnectorType.ResoniteAPI && NamedApp.Resonite
        || connector.type === ConnectorType.ChilloutVRAPI && NamedApp.ChilloutVR
        || connector.type === ConnectorType.ClusterAPI && NamedApp.Cluster
        || connector.type === ConnectorType.GenericServerViewer && NamedApp.GenericServerViewer
        || NamedApp.NotNamed;

    const isServerViewer = connector.type === ConnectorType.GenericServerViewer;
    const isServerFile = isServerViewer && connector.serverFile != null;
    const [newServer, setNewServer] = useState('');
    const [serverError, setServerError] = useState(false);

    const [serverFile, setServerFile] = useState(connector.serverFile ?? '');
    const [serverFileError, setServerFileError] = useState(false);
    const [acceptAnyThumbnail, setAcceptAnyThumbnail] = useState(!connector.thumbnailHosts);
    const [thumbnailHosts, setThumbnailHosts] = useState((connector.thumbnailHosts ?? []).join(' '));

    // The backend stores the full path, which may differ from what was typed.
    useEffect(() => setServerFile(connector.serverFile ?? ''), [connector.serverFile]);

    const saveServerFile = async (path: string) => {
        const error = await dotNetApi.dataCollectionApiSetServerFile(connector.guid, path);
        setServerFileError(!!error);
        if (!error) {
            onConnectorUpdated();
        }
    };

    const saveThumbnailHosts = async (acceptAny: boolean, hosts: string) => {
        setAcceptAnyThumbnail(acceptAny);
        await dotNetApi.dataCollectionApiSetThumbnailHosts(connector.guid, acceptAny, hosts);
        onConnectorUpdated();
    };

    const addServer = async () => {
        if (!newServer.trim()) return;
        const error = await dotNetApi.dataCollectionApiAddServer(connector.guid, newServer);
        setServerError(!!error);
        if (!error) {
            setNewServer('');
            onConnectorUpdated();
        }
    };

    const removeServer = async (address: string) => {
        await dotNetApi.dataCollectionApiRemoveServer(connector.guid, address);
        onConnectorUpdated();
    };

    const tempAccount: FrontConnectorAccount = {
        inAppDisplayName: isServerFile ? (connector.serverFileApps?.join(', ') || t('connectors.serverFile.title'))
            : isServerViewer ? t('connectors.serverViewer.name') : `Adding a new ${virtualApp == NamedApp.NotNamed && 'Offline' || virtualApp} connection...`,
        qualifiedAppName: 'internal.imposter',
        inAppIdentifier: '???',
        namedApp: virtualApp,
    };

    const tryLogin = async () => {
        setIsRequestInProgress(true);
        if (!isInTwoFactorMode) {
            const json = await dotNetApi.dataCollectionApiTryLogin(connector.guid, login, password, twoFactorCode, stayLoggedIn);
            setIsRequestInProgress(false);
            const obj: ConnectionAttemptResult = JSON.parse(json);
            if (obj.type === ConnectionAttemptResultType.NeedsTwoFactorCode) {
                setIsInTwoFactorMode(true);
                setIsTwoFactorEmail(obj.isTwoFactorEmail)
                setLogin('');
                setPassword('');
            }
            else if (obj.type === ConnectionAttemptResultType.Success) {
                setIsInTwoFactorMode(false);
                setLogin('');
                setPassword('');
                setIsTwoFactorEmail(false)
                setTwoFactorCode('')
                connector.isLoggedIn = true; // Prevents the input fields from being shown until the parent fetches the connector state
                onConnectorUpdated();
            }
        }
        else {
            const json = await dotNetApi.dataCollectionApiTryTwoFactor(connector.guid, isTwoFactorEmail, twoFactorCode, stayLoggedIn);
            setIsRequestInProgress(false);
            const obj: ConnectionAttemptResult = JSON.parse(json);
            if (obj.type === ConnectionAttemptResultType.Success) {
                setIsInTwoFactorMode(false);
                setLogin('');
                setPassword('');
                setTwoFactorCode('')
                connector.isLoggedIn = true; // Prevents the input fields from being shown until the parent fetches the connector state
                onConnectorUpdated();
            }
        }
    }

    const tryLogout = async () => {
        setIsRequestInProgress(true);
        const json = await dotNetApi.dataCollectionApiTryLogout(connector.guid);
        setIsRequestInProgress(false);
        const obj: ConnectionAttemptResult = JSON.parse(json);
        if (obj.type === ConnectionAttemptResultType.LoggedOut) {
            connector.isLoggedIn = false;
            onConnectorUpdated();
        }
    }

    const openPrivacyDocs = async () => {
        await dotNetApi.appApiOpenLink('https://docs.hai-vr.dev/docs/xyvr/privacy');
    };

    return (
        <div className="connector-card">
            {connector.account && (
                <Account account={connector.account as FrontAccount} debugMode={debugMode} imposter={false} showAlias={false} showNotes={false} isSessionView={false} showCopyToClipboard={true} />
            )}
            {!connector.account && (
                <Account account={tempAccount as FrontAccount} debugMode={DISABLED_DEBUG_FLAGS} imposter={true} showAlias={false} showNotes={false} isSessionView={false} />
            )}

            {isServerViewer && !isServerFile && (
                <div className="input-fields">
                    <h3 className="input-title">{t('connectors.servers.title')}</h3>
                    {(connector.servers ?? []).map(address => (
                        <div className="server-row" key={address}>
                            <span>{_D2(address, debugMode, undefined, DemonstrationMode.EverythingButSessionNames)}</span>
                            <button type="button" className="icon-button" title={t('connectors.servers.remove', {address: _D2(address, debugMode, undefined, DemonstrationMode.EverythingButSessionNames)})}
                                    onClick={() => removeServer(address)}><X size={16}/></button>
                        </div>
                    ))}
                    <input
                        type={debugMode.demoMode !== DemonstrationMode.Disabled ? 'password' : 'text'}
                        placeholder={t('connectors.servers.placeholder')}
                        value={newServer}
                        onChange={(e) => { setNewServer(e.target.value); setServerError(false); }}
                        onKeyDown={(e) => e.key === 'Enter' && addServer()}
                        className="login-input"
                    />
                    {serverError && <p className="warning-message">{t('connectors.servers.invalid')}</p>}
                    <button onClick={() => addServer()} disabled={!newServer.trim()}>{t('connectors.servers.add')}</button>
                    <p className="info-message">{t('connectors.servers.description')}</p>
                </div>
            )}

            {isServerFile && (
                <div className="input-fields">
                    <h3 className="input-title">{t('connectors.serverFile.title')}</h3>
                    <input
                        type={debugMode.demoMode !== DemonstrationMode.Disabled ? 'password' : 'text'}
                        placeholder={t('connectors.serverFile.placeholder')}
                        value={serverFile}
                        onChange={(e) => { setServerFile(e.target.value); setServerFileError(false); }}
                        onKeyDown={(e) => e.key === 'Enter' && saveServerFile(serverFile)}
                        className="login-input"
                    />
                    {serverFileError && <p className="warning-message">{t('connectors.serverFile.invalid')}</p>}
                    {connector.serverFileProblem && <p className="warning-message">{t('connectors.serverFile.problem')} {debugMode.demoMode === DemonstrationMode.Disabled && connector.serverFileProblem}</p>}
                    <button onClick={() => saveServerFile(serverFile)} disabled={!serverFile.trim() || serverFile === (connector.serverFile ?? '')}>{t('connectors.serverFile.save')}</button>
                    <label className="checkbox-container">
                        <input type="checkbox" checked={acceptAnyThumbnail} onChange={(e) => saveThumbnailHosts(e.target.checked, thumbnailHosts)}/>
                        {t('connectors.serverFile.acceptAnyThumbnail')}
                    </label>
                    {!acceptAnyThumbnail && <input
                        type="text"
                        placeholder={t('connectors.serverFile.hosts')}
                        value={thumbnailHosts}
                        onChange={(e) => setThumbnailHosts(e.target.value)}
                        onBlur={() => saveThumbnailHosts(false, thumbnailHosts)}
                        onKeyDown={(e) => e.key === 'Enter' && saveThumbnailHosts(false, thumbnailHosts)}
                        className="login-input"
                    />}
                    <p className="info-message">{t('connectors.serverFile.description')}</p>
                </div>
            )}

            {!isServerViewer && !connector.isLoggedIn && (
                <div className="input-fields">
                    {(connector.type !== 'Offline' && !isInTwoFactorMode) && (
                        <>
                            <h3 className="input-title">Connect to your {virtualApp} account</h3>
                            {connector.type === ConnectorType.ChilloutVRAPI && (<div className="pill-toggle">
                                <button
                                    type="button"
                                    className={`pill-option ${!useAccessKey ? 'active' : ''}`}
                                    onClick={() => setUseAccessKey(false)}
                                    disabled={isRequestInProgress}
                                    title={t('connector.email.title')}
                                    aria-label={t('connector.email.label')}
                                >
                                    {t('connector.email.label')}
                                </button>
                                <button
                                    type="button"
                                    className={`pill-option ${useAccessKey ? 'active' : ''}`}
                                    onClick={() => setUseAccessKey(true)}
                                    disabled={isRequestInProgress}
                                    title={t('connector.accessKey.title')}
                                    aria-label={t('connector.accessKey.label')}
                                >
                                    {t('connector.accessKey.label')}
                                </button>
                            </div>)}
                            {(connector.type === ConnectorType.VRChatAPI || connector.type === ConnectorType.ResoniteAPI || connector.type === ConnectorType.ChilloutVRAPI) && <>
                            <input
                                type={debugMode.demoMode !== DemonstrationMode.Disabled && 'password' || 'text'}
                                placeholder={connector.type === ConnectorType.VRChatAPI && "Username/Email" || connector.type === ConnectorType.ChilloutVRAPI && "Email" || "Username"}
                                value={login}
                                onChange={(e) => setLogin(e.target.value)}
                                className="login-input"
                                disabled={isRequestInProgress}
                            />
                            <input
                                type="password"
                                placeholder="Password"
                                value={password}
                                onChange={(e) => setPassword(e.target.value)}
                                className="password-input"
                                disabled={isRequestInProgress}
                            />
                            {connector.type === ConnectorType.ResoniteAPI && <input
                                type={debugMode.demoMode !== DemonstrationMode.Disabled && 'password' || 'text'}
                                placeholder="2FA"
                                value={twoFactorCode}
                                onChange={(e) => setTwoFactorCode(e.target.value)}
                                className="password-input"
                                disabled={isRequestInProgress}
                            />}
                            <label className="checkbox-container">
                                <input
                                    type="checkbox"
                                    checked={stayLoggedIn}
                                    onChange={(e) => setStayLoggedIn(e.target.checked)}
                                    disabled={isRequestInProgress}
                                />
                                Stay logged in
                            </label>
                            </>}
                            {connector.type === ConnectorType.ClusterAPI && <input
                                type="password"
                                placeholder="Bearer token"
                                value={password}
                                onChange={(e) => setPassword(e.target.value)}
                                className="password-input"
                                disabled={isRequestInProgress}
                            />}
                            {connector.type === 'ResoniteAPI' && login.toLowerCase().startsWith('u-')
                                && <p className="warning-message">
                                    <span className="warning-icon">⚠️</span>
                                    Please enter your username; not your user ID.
                                </p>
                            }
                            {connector.type === ConnectorType.ResoniteAPI && /.@./.test(login)
                                && <p className="warning-message">
                                    <span className="warning-icon">⚠️</span>
                                    Please enter your username; not your email address.<br/>
                                    If your username has a @ symbol in it, ignore this message and continue to login.
                                </p>
                            }
                            <button title={t('connector.login.title', { app: virtualApp })} onClick={() => tryLogin()} disabled={(connector.type !== ConnectorType.ClusterAPI && !login) || !password || isRequestInProgress}>{t('connector.login.label', { app: virtualApp })}</button>
                            <p className="info-message">
                                {stayLoggedIn && connector.type === ConnectorType.ResoniteAPI && 'This application does not store your email and password, only a connection token that expires in 30 days. '}
                                {stayLoggedIn && connector.type === ConnectorType.VRChatAPI && 'This application does not store your password, only a cookie. '}
                                {stayLoggedIn && connector.type === ConnectorType.ChilloutVRAPI && 'This application does not store your email and password, only an authentication key. '}
                                {connector.type === ConnectorType.ResoniteAPI && <>All data is stored locally. Requests are sent directly to the Resonite API from your machine. XYVR does not operate any server, and data is never transmitted to a third-party. </>}
                                {connector.type === ConnectorType.VRChatAPI && <>All data is stored locally. Requests are sent directly to the VRChat API from your machine. XYVR does not operate any server, and data is never transmitted to a third-party. </>}
                                {connector.type === ConnectorType.ChilloutVRAPI && <>All data is stored locally. Requests are sent directly to the ChilloutVR API from your machine. XYVR does not operate any server, and data is never transmitted to a third-party. </>}
                                <a className="link-pointer" title="Open privacy and data considerations docs in your browser" onClick={openPrivacyDocs} onAuxClick={(e) => e.button === 1 && openPrivacyDocs()} onMouseDown={(e) => e.preventDefault()}>Learn more about our privacy considerations.</a>
                            </p>

                        </>
                    )}
                    {isInTwoFactorMode && (
                        <>
                            <h3 className="input-title">{t('connector.enter2fa.title', { app: virtualApp, method: isTwoFactorEmail ? 'Email' : 'Authenticator' })}</h3>
                            <input
                                type={debugMode.demoMode !== DemonstrationMode.Disabled && 'password' || 'text'}
                                placeholder={t('connector.enter2fa.placeholder', { method: isTwoFactorEmail ? 'Email' : 'Authenticator' })}
                                value={twoFactorCode}
                                onChange={(e) => setTwoFactorCode(e.target.value)}
                                className="login-input"
                                disabled={isRequestInProgress}
                            />
                            <button title={t('connector.confirm.title')} onClick={() => tryLogin()} disabled={!twoFactorCode || isRequestInProgress}>{t('connector.confirm.label')}</button>
                        </>
                    )}
                </div>
            )}

            {networkUsage && (
                <div className="network-usage" title={t('connection.networkUsage.title')}>
                    {([['minute', networkUsage.lastMinute], ['fiveMinutes', networkUsage.last5Minutes], ['hour', networkUsage.lastHour], ['day', networkUsage.lastDay]] as const).map(([period, bytes]) => (
                        <div key={period}>
                            <span className="network-usage-period">{t(`connection.networkUsage.${period}`)}</span>
                            <span>{formatBytes(bytes)}</span>
                        </div>
                    ))}
                </div>
            )}

            <div className="connector-actions">
                {!isServerViewer && connector.isLoggedIn && (
                    <button title={t('connection.collect.title')} disabled={isCollectingData || isRequestInProgress}
                            onClick={() => dotNetApi.dataCollectionApiStartDataCollectionFor(connector.guid)}>{t('connection.collect.label')}</button>
                )}
                {connector.isLoggedIn && (
                    <button title={t('connection.logOut.title')} className="delete-button" onClick={() => tryLogout()} disabled={isRequestInProgress}>{t('connection.logOut.label')}</button>
                )}
                <button
                    disabled={isRequestInProgress || !isInTwoFactorMode && (!!login || !!password) || isInTwoFactorMode && !!twoFactorCode}
                    className={`delete-button ${deleteState?.confirming ? '' : ''}`}
                    onClick={() => onDeleteClick(connector.guid)}
                    title={deleteState?.confirming ? t('connection.removeConfirm.title') : t('connection.remove.title')}
                >
                    {deleteState?.confirming ? <><TriangleAlert /> {t('connection.removeConfirm.label')}</> : <><X /><span>{t('connection.remove.label')}</span></>}
                </button>
            </div>
        </div>
    );
};

export default Connector;
