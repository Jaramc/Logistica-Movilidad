import { createContext, useContext } from 'react';

/** Muestra un aviso breve que se va solo. Solo confirma: un error que pida hacer algo va en un Alert, que se queda. */
export const AvisosContext = createContext<(texto: string) => void>(() => undefined);

export const useAvisar = () => useContext(AvisosContext);
