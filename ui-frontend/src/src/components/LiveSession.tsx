import React, {useState} from "react";
import {AppIcon} from "./AppIcon.tsx";
import Account from "./Account.tsx";
import {type FrontLiveSession, LiveSessionMarker, type LiveSessionMarkerType} from "../types/LiveUpdateTypes.ts";
import {type FrontAccount, type FrontIndividual, NamedApp} from "../types/CoreTypes.ts";
import {type DebugFlags, DemonstrationMode} from "../types/DebugFlags.ts";
import {_D, _D2} from "../haiUtils.ts";
import {useTranslation} from "react-i18next";
import {DotNetApi} from "../DotNetApi.ts";
import {IdCard, Server, Clipboard, Globe, Mail, SquareArrowDownRight} from "lucide-react";
import {SupportedAppsByNamedApp} from "../supported-apps.tsx";

/** A known participant of a session, resolved to the account and the individual it belongs to. */
export interface KnownParticipant {
    individual: FrontIndividual,
    account: FrontAccount
}

interface LiveSessionProps {
    liveSession: FrontLiveSession,
    /** Known participants resolved by the caller. Only needed when not mini. */
    knownParticipants?: KnownParticipant[],
    debugMode: DebugFlags,
    mini: boolean,
    resoniteShowSubSessions?: boolean,
    setModalIndividual?: (individual: FrontIndividual) => void,
    portraits?: boolean
}

const NO_PARTICIPANTS: KnownParticipant[] = [];

// The caller rebuilds the knownParticipants array whenever any individual changes, so compare its elements instead of the array,
// otherwise every session card re-renders on each live update.
function areLiveSessionPropsEqual(prev: LiveSessionProps, next: LiveSessionProps) {
    const keys = new Set([...Object.keys(prev), ...Object.keys(next)]) as Set<keyof LiveSessionProps>;
    for (const key of keys) {
        if (key === 'knownParticipants') {
            const a = prev.knownParticipants ?? NO_PARTICIPANTS;
            const b = next.knownParticipants ?? NO_PARTICIPANTS;
            if (a.length !== b.length) return false;
            for (let i = 0; i < a.length; i++) {
                if (a[i].individual !== b[i].individual || a[i].account !== b[i].account) return false;
            }
        } else if (!Object.is(prev[key], next[key])) {
            return false;
        }
    }
    return true;
}

export const LiveSession = React.memo(function LiveSession({
                                liveSession,
                                knownParticipants = NO_PARTICIPANTS,
                                debugMode,
                                mini,
                                resoniteShowSubSessions = true,
                                setModalIndividual = undefined,
                                portraits
                            }: LiveSessionProps) {
    const dotNetApi = new DotNetApi();
    const {t} = useTranslation();

    // @ts-ignore
    const [showSlots, setShowSlots] = useState(false);
    const [showParticipants, setShowParticipants] = useState(false);

    const supportedApp = SupportedAppsByNamedApp[liveSession.namedApp];

    let specialCapacity = liveSession.sessionCapacity || liveSession.virtualSpaceDefaultCapacity || '?';
    const vscap = liveSession.virtualSpaceDefaultCapacity || liveSession.sessionCapacity || 0;
    const sesscap = liveSession.sessionCapacity || 0;
    if (vscap < sesscap) {
        specialCapacity = `${sesscap} (${vscap} + ${sesscap - vscap})`;
    }

    const showRemainingSlots = 5;
    const actualAttendance = Math.max(liveSession.currentAttendance || 0, liveSession.participants.length);
    const attendenceUnknownMarker = liveSession.currentAttendance ? '' : '?';
    // Replace all spaces with NBSP
    const capacityStr = `${actualAttendance}${attendenceUnknownMarker} / ${specialCapacity}`.replaceAll(" ", "\u00a0");
    const capacityDisplay = actualAttendance > sesscap ? actualAttendance : Math.min(actualAttendance + showRemainingSlots, sesscap);
    const hasMore = sesscap - actualAttendance > showRemainingSlots;

    const makeGameClientJoinOrSelfInvite = async () => {
        if (liveSession.canJoin) {
            await dotNetApi.liveApiJoinServer(liveSession.guid);
            return;
        }
        await dotNetApi.liveApiMakeGameClientJoinOrSelfInvite(liveSession.namedApp, liveSession.callerInAppIdentifier, liveSession.inAppSessionIdentifier);
    };

    function LocalizeAccessLevel(markers: LiveSessionMarkerType[]) {
        return supportedApp?.getAccessLevelText(markers) || '';
    }

    const isHeadless = liveSession.markers.includes(LiveSessionMarker.ResoniteHeadless);
    const accessLevel = LocalizeAccessLevel(liveSession.markers);

    const copyLinkToProfileIdentifier = async () => {
        const link = liveSession.webUrl || supportedApp?.getSessionLink(liveSession.inAppSessionIdentifier, liveSession.supplementalIdentifier) || '';
        await navigator.clipboard.writeText(link);
    };

    const openLink = async () => {
        const link = liveSession.webUrl || supportedApp?.getSessionLink(liveSession.inAppSessionIdentifier, liveSession.supplementalIdentifier) || '';
        await dotNetApi.appApiOpenLink(link);
    };

    // One span per square, including the remaining slots. Only used when the remaining slots are shown.
    const renderSquaresWithSlots = () => (
        <div className="participation-squares">
            {Array.from({length: capacityDisplay}, (_, index) => (
                <>
                    {index % 20 == 0 && index != 0 && <br/>}
                    {index < actualAttendance && <span key={index} style={{
                        width: '10px',
                        height: '10px',
                        display: 'inline-block',
                        background: index < liveSession.participants.length ? 'var(--status-online)' : 'var(--text-primary)',
                        margin: '1px',
                        marginRight: '2px',
                        marginBottom: '-1px',
                        lineHeight: 0
                    }}></span>}
                    {showSlots && index >= actualAttendance && <span key={index} style={{
                        opacity: hasMore ? `${100 - (index - actualAttendance) / showRemainingSlots * 100}%` : '100%',
                        width: '10px',
                        height: '10px',
                        display: 'inline-block',
                        margin: '1px',
                        marginRight: '2px',
                        marginBottom: '-1px',
                        lineHeight: 0,
                        textAlign: 'center'
                    }}>&#183;</span>}
                </>
            ))}
        </div>);

    // One square per attendee, 20 per line. Each line is drawn with at most two spans (known participants, then others)
    // whose background repeats a 10px square every 13px, instead of one span per square: sessions can have dozens of
    // attendees, and the thousands of spans made layout and painting slower.
    const squareLines: React.ReactNode[] = [];
    const lineCount = capacityDisplay > 0 ? Math.floor((capacityDisplay - 1) / 20) + 1 : 0;
    for (let line = 0; line < lineCount; line++) {
        if (line > 0) squareLines.push(<br key={`br${line}`}/>);
        const start = line * 20;
        const count = Math.max(0, Math.min(20, actualAttendance - start));
        const known = Math.max(0, Math.min(count, liveSession.participants.length - start));
        if (known > 0) squareLines.push(<span key={`k${line}`} className="participation-run participation-run-known" style={{width: `${known * 13}px`}}></span>);
        if (count - known > 0) squareLines.push(<span key={`o${line}`} className="participation-run participation-run-other" style={{width: `${(count - known) * 13}px`}}></span>);
    }

    const participationSquares = (
    <>
        {showSlots ? renderSquaresWithSlots() : <div className="participation-squares">{squareLines}</div>}
        <div style={{textAlign: "center"}} title={capacityStr}>{capacityStr}</div>
    </>);

    const background = liveSession.thumbnailUrl && `url(${liveSession.thumbnailUrl}), var(--live-session-overlay)`
        || liveSession.thumbnailHash && `url(${dotNetApi.WorldThumbnailHashToUrl(liveSession.thumbnailHash)}), var(--live-session-overlay)`
        || 'var(--live-session-overlay)';
    return (<div key={liveSession.guid} className={`live-session-card live-session-thumbnail-bg ${liveSession.participants.length > 4 ? 'full-width' : ''}`}>
        <div style={{
            position: 'relative',
            height: '100%'
        }}>
            <div style={{
                // Don't use the "background" shorthand here: when the thumbnail arrives, React would only rewrite that one,
                // which resets the size, position and repeat set below, and they would not be applied again.
                backgroundImage: background,
                // filter: liveSession.isVirtualSpacePrivate || debugMode.demoMode === DemonstrationMode.Everything ? 'blur(10px)' : 'none',
                // backdropFilter: liveSession.isVirtualSpacePrivate || debugMode.demoMode === DemonstrationMode.Everything ? 'blur(10px)' : 'none',
                backgroundBlendMode: 'var(--live-session-blend-mode), normal',
                backgroundSize: 'cover',
                backgroundPosition: 'center',
                backgroundRepeat: 'no-repeat',
                position: 'absolute',
                inset: 0,
                filter: 'var(--live-session-grayscale)',
            }} className="live-session-background-image"></div>
            <div style={{
                position: 'relative',
                display: 'flex',
                flexDirection: 'column',
                zIndex: 1,
                padding: '1rem',
                height: '100%',
                boxSizing: 'border-box'
            }}>
                <div className="live-session-header">
                    <div className="live-session-world" style={{display: 'flex', alignItems: 'center', gap: '0.5rem'}}>
                        {!mini && <div style={{marginRight: '12px'}}><AppIcon namedApp={liveSession.namedApp} color={liveSession.customApp?.color} icon={liveSession.customApp?.icon}/></div>}
                        <div style={{
                            display: 'flex',
                            flexDirection: 'column',
                            alignItems: 'flex-start',
                            gap: '0.25rem'
                        }}>
                            <span
                                title={liveSession.displayAddress
                                    ? `${capacityStr}\n${_D2(liveSession.displayAddress, debugMode, undefined, DemonstrationMode.EverythingButSessionNames)}`
                                    : capacityStr}>{_D2(liveSession.inAppVirtualSpaceName || '', debugMode, undefined, DemonstrationMode.EverythingButSessionNames) || t('live.session.unnamed')}</span>
                            {liveSession.customApp &&
                                <span className="live-session-name">{liveSession.customApp.name}</span>}
                            {liveSession.inAppSessionName && liveSession.namedApp !== NamedApp.GenericServerViewer &&
                                <span className="live-session-name"
                                      title={capacityStr}>{_D2(liveSession.inAppSessionName || '', debugMode) || t('live.session.unnamed')}</span>}
                        </div>
                    </div>
                </div>
                {!mini && <div className="live-session-participants">
                    {showParticipants && 
                    <div className="live-session-all-participants-outer">
                        <div className="live-session-all-participants">
                            {liveSession.allParticipants.filter(x=> x.unknownAccount != null).map(p => <span>{p.unknownAccount?.inAppDisplayName ?? p.unknownAccount?.inAppIdentifier}</span>)}
                        </div>
                    </div>}
                    <div className="session-accounts-container">
                        <div className="live-session-accounts-grid">
                            {knownParticipants.map(({individual, account}) => (
                                <Account
                                    key={account.inAppIdentifier}
                                    account={account}
                                    imposter={false}
                                    showAlias={false}
                                    showNotes={false}
                                    debugMode={debugMode}
                                    showSession={false}
                                    isSessionView={true}
                                    resoniteShowSubSessions={resoniteShowSubSessions}
                                    clickOpensIndividual={individual}
                                    setModalIndividual={setModalIndividual}
                                    illustrativeDisplay={true}
                                    portrait={portraits}
                                />
                            ))}
                        </div>
                    </div>
                </div>}

                {!mini && liveSession.allParticipants.length > 0 ?
                    <button onClick={() => setShowParticipants(!showParticipants)} className="count-container">
                        {participationSquares}
                    </button>
                    :
                    <div className="count-container">
                        <div style={{
                            textWrap: 'nowrap',
                            textAlign: 'left',
                            lineHeight: '13px',
                            margin: '0 auto',
                            marginBottom: '5px',
                            width: 'fit-content'
                        }}>
                            {participationSquares}
                        </div>
                    </div>}
                {liveSession.organizerName &&
                    <span className="live-session-organizer">{_D(liveSession.organizerName, debugMode)}</span>}
                <div style={{ display: 'flex', alignItems: 'center', gap: '0.5rem', justifyContent: 'space-between' }}>
                    <span>{liveSession.ageGated === true && <span title={t('live.session.markers.vrcAgeVerificationRequired')}><IdCard className="marker-age-verification-required" size={16} style={{marginRight: '6px'}} /></span>}
                        {isHeadless && <span title={t('live.session.markers.resoniteHeadless')}><Server size={16} style={{marginRight: '6px'}} /></span>}
                        {accessLevel}</span>
                    <div className="row-of-buttons">
                        {(supportedApp?.isSessionOpenableOnWeb || liveSession.webUrl) && <button
                            onClick={copyLinkToProfileIdentifier}
                            className="icon-button"
                            title={t('account.copyLinkToSession.title', {app: liveSession.customApp?.name ?? liveSession.namedApp})}
                        >
                            <Clipboard size={16}/>
                        </button>}
                        {(supportedApp?.isSessionOpenableOnWeb || liveSession.webUrl) && (
                            <a
                                onClick={openLink} onAuxClick={(e) => e.button === 1 && openLink()}
                                onMouseDown={(e) => e.preventDefault()}
                                rel="noopener noreferrer"
                                className="icon-button link-pointer"
                                title={t('account.openSession.title', {app: liveSession.customApp?.name ?? liveSession.namedApp})}
                            >
                                <Globe size={16}/>
                            </a>
                        )}
                        {(liveSession.namedApp !== NamedApp.GenericServerViewer || liveSession.canJoin) && <a
                            onClick={makeGameClientJoinOrSelfInvite}
                            onAuxClick={(e) => e.button === 1 && makeGameClientJoinOrSelfInvite()}
                            onMouseDown={(e) => e.preventDefault()}
                            rel="noopener noreferrer"
                            className="icon-button link-pointer"
                            title={t(supportedApp?.isJoinButtonMessage ? 'ui.inviteYourself.title' : 'ui.joinSession.title')}
                        >
                            {supportedApp?.isJoinButtonMessage && <Mail size={16} /> || <SquareArrowDownRight size={16}/>}
                        </a>}
                    </div>
                </div>
            </div>
        </div>
    </div>);
}, areLiveSessionPropsEqual);
