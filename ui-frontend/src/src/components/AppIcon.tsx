import {Component} from "react";
import {type NamedAppType} from "../types/CoreTypes.ts";
import clsx from "clsx";
import {SupportedAppsByNamedApp} from "../supported-apps.tsx";

interface AppIconProps {
    namedApp: NamedAppType,
    mini?: boolean,
    color?: string,
    /** A data: URI, checked by the backend. */
    icon?: string
}

export class AppIcon extends Component<AppIconProps> {
    render() {
        const {namedApp, mini, color, icon} = this.props;

        const supportedApp = SupportedAppsByNamedApp[namedApp];

        return (<div className={clsx('app-icon', supportedApp?.iconClass, {
            'app-icon-mini': mini
        })} style={color ? {background: color} : undefined}>
            {icon ? <img src={icon} alt="" className="app-icon-custom"/> : supportedApp?.getIcon() || '❓'}
        </div>)
    }
}